using Microsoft.Extensions.Options;
using RabbitMQ.Client;

namespace Mistruna.Core.Messaging.RabbitMq.Internal;

internal sealed class RabbitEventPublisher(IOptions<RabbitMqOptions> options) : IRabbitEventPublisher, IAsyncDisposable
{
    internal const string TraceParentHeader = "traceparent";

    private readonly SemaphoreSlim _lock = new(1, 1);
    private IConnection? _connection;
    private IChannel? _channel;

    public async Task PublishAsync(EventEnvelope envelope, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(envelope);

        var properties = new BasicProperties
        {
            ContentEncoding = "utf-8",
            ContentType = "application/json",
            MessageId = envelope.Id.ToString(),
            Persistent = true,
            Type = envelope.Name
        };

        if (envelope.TraceParent is not null)
        {
            properties.Headers = new Dictionary<string, object?> { [TraceParentHeader] = envelope.TraceParent };
        }

        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var channel = await GetChannelAsync(cancellationToken).ConfigureAwait(false);
            await channel
                .BasicPublishAsync(options.Value.EventsExchange, envelope.Name, false, properties, envelope.Body, cancellationToken)
                .ConfigureAwait(false);
        }
        catch
        {
            // The state of the channel is unknown now: the next event opens a new connection.
            await CloseAsync().ConfigureAwait(false);
            throw;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await CloseAsync().ConfigureAwait(false);
        _lock.Dispose();
    }

    private async Task<IChannel> GetChannelAsync(CancellationToken cancellationToken)
    {
        if (_channel is { IsOpen: true })
        {
            return _channel;
        }

        await CloseAsync().ConfigureAwait(false);

        var factory = RabbitConnectionFactory.Create(options.Value);
        factory.AutomaticRecoveryEnabled = false;
        _connection = await factory.CreateConnectionAsync(cancellationToken).ConfigureAwait(false);

        // With tracked confirmations BasicPublishAsync waits for the broker and throws when it refuses the message.
        _channel = await _connection
            .CreateChannelAsync(
                new CreateChannelOptions(
                    publisherConfirmationsEnabled: true,
                    publisherConfirmationTrackingEnabled: true),
                cancellationToken)
            .ConfigureAwait(false);
        await _channel
            .ExchangeDeclareAsync(
                options.Value.EventsExchange,
                ExchangeType.Topic,
                durable: true,
                autoDelete: false,
                cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        return _channel;
    }

    private async Task CloseAsync()
    {
        var (channel, connection) = (_channel, _connection);
        (_channel, _connection) = (null, null);

        try
        {
            if (channel is not null)
            {
                await channel.DisposeAsync().ConfigureAwait(false);
            }

            if (connection is not null)
            {
                await connection.DisposeAsync().ConfigureAwait(false);
            }
        }
        catch (Exception)
        {
            // The connection is already broken.
        }
    }
}
