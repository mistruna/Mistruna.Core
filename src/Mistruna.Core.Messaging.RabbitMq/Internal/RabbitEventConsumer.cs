using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace Mistruna.Core.Messaging.RabbitMq.Internal;

internal sealed record RabbitEventSubscription(
    string Queue,
    IReadOnlyCollection<string> EventNames,
    Func<IServiceProvider, EventEnvelope, CancellationToken, Task> Handler);

/// <summary>
/// Reads one queue, one event at a time. When the service has several instances, one of them reads and another takes
/// over when it stops, so the order of events is kept. Reconnects after any failure of the broker, repeats a failed event after
/// <see cref="RabbitMqOptions.RetryDelays"/> and then moves it to the queue with the suffix <c>.dead</c>.
/// </summary>
internal sealed class RabbitEventConsumer(
    RabbitEventSubscription subscription,
    IOptions<RabbitMqOptions> options,
    IServiceScopeFactory scopeFactory,
    ILogger<RabbitEventConsumer> logger) : BackgroundService
{
    private static readonly ActivitySource ActivitySource = new("Mistruna.Core.Messaging");

    private static readonly TimeSpan[] DefaultRetryDelays =
        [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30)];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ConsumeUntilDisconnectedAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogWarning(
                    ex,
                    "Queue {Queue} is not available, the next attempt is in {Delay}.",
                    subscription.Queue,
                    options.Value.ReconnectDelay);
            }

            await Task.Delay(options.Value.ReconnectDelay, stoppingToken)
                .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private async Task ConsumeUntilDisconnectedAsync(CancellationToken stoppingToken)
    {
        var factory = RabbitConnectionFactory.Create(options.Value);
        factory.AutomaticRecoveryEnabled = false;
        await using var connection = await factory.CreateConnectionAsync(stoppingToken).ConfigureAwait(false);
        await using var channel = await connection
            .CreateChannelAsync(cancellationToken: stoppingToken)
            .ConfigureAwait(false);
        await DeclareTopologyAsync(channel, stoppingToken).ConfigureAwait(false);

        var disconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        channel.ChannelShutdownAsync += (_, reason) =>
        {
            disconnected.TrySetException(new InvalidOperationException($"The channel was closed: {reason.ReplyText}"));
            return Task.CompletedTask;
        };

        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.ReceivedAsync += async (_, delivery) =>
        {
            var handled = await TryHandleAsync(delivery, stoppingToken).ConfigureAwait(false);
            if (handled is null || !channel.IsOpen)
            {
                return; // Not acknowledged: the broker delivers the event again.
            }

            if (handled.Value)
            {
                await channel.BasicAckAsync(delivery.DeliveryTag, false, stoppingToken).ConfigureAwait(false);
            }
            else
            {
                await channel.BasicNackAsync(delivery.DeliveryTag, false, false, stoppingToken).ConfigureAwait(false);
            }
        };

        await channel.BasicConsumeAsync(subscription.Queue, false, consumer, stoppingToken).ConfigureAwait(false);
        await disconnected.Task.WaitAsync(stoppingToken).ConfigureAwait(false);
    }

    private async Task DeclareTopologyAsync(IChannel channel, CancellationToken cancellationToken)
    {
        var deadQueue = $"{subscription.Queue}.dead";
        var exchange = options.Value.EventsExchange;

        await channel
            .ExchangeDeclareAsync(exchange, ExchangeType.Topic, true, false, cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        await channel
            .QueueDeclareAsync(deadQueue, true, false, false, cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        await channel
            .QueueDeclareAsync(
                subscription.Queue,
                true,
                false,
                false,
                new Dictionary<string, object?>
                {
                    ["x-dead-letter-exchange"] = string.Empty,
                    ["x-dead-letter-routing-key"] = deadQueue,
                    ["x-single-active-consumer"] = true
                },
                cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        foreach (var eventName in subscription.EventNames)
        {
            await channel
                .QueueBindAsync(subscription.Queue, exchange, eventName, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
        }

        await channel.BasicQosAsync(0, 10, false, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>True - handled, false - give up, null - the service is stopping.</summary>
    private async Task<bool?> TryHandleAsync(BasicDeliverEventArgs delivery, CancellationToken stoppingToken)
    {
        if (!Guid.TryParse(delivery.BasicProperties.MessageId, out var id))
        {
            logger.LogError("An event without an id was moved from {Queue} to the dead queue.", subscription.Queue);
            return false;
        }

        // The buffer of the delivery is reused by the client after the first await.
        var envelope = new EventEnvelope(id, delivery.RoutingKey, delivery.Body.ToArray(), TraceParent(delivery));
        using var activity = ActivitySource.StartActivity($"handle {envelope.Name}", ActivityKind.Consumer, envelope.TraceParent);
        var delays = options.Value.RetryDelays ?? DefaultRetryDelays;

        for (var attempt = 0; ; attempt++)
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                await subscription.Handler(scope.ServiceProvider, envelope, stoppingToken).ConfigureAwait(false);
                return true;
            }
            catch (Exception) when (stoppingToken.IsCancellationRequested)
            {
                return null;
            }
            catch (Exception ex) when (attempt < delays.Length)
            {
                logger.LogWarning(ex, "Event {EventName} {EventId} failed, attempt {Attempt}.", envelope.Name, id, attempt + 1);
            }
            catch (Exception ex)
            {
                logger.LogError(
                    ex, "Event {EventName} {EventId} was moved from {Queue} to the dead queue.", envelope.Name, id, subscription.Queue);
                return false;
            }

            await Task.Delay(delays[attempt], stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private static string? TraceParent(BasicDeliverEventArgs delivery) =>
        delivery.BasicProperties.Headers?.TryGetValue(RabbitEventPublisher.TraceParentHeader, out var value) == true &&
        value is byte[] bytes
            ? Encoding.UTF8.GetString(bytes)
            : null;
}
