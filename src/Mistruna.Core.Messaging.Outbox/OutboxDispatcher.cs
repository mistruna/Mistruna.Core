using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Mistruna.Core.Messaging.RabbitMq;

namespace Mistruna.Core.Messaging.Outbox;

/// <summary>
/// Sends saved events in the order of their saving. Only one instance of the service sends at a time, otherwise the
/// events of one booking could overtake each other. A crash between the confirmation and the commit sends an event again, which the inbox of a consumer ignores.
/// </summary>
internal sealed class OutboxDispatcher<TContext>(
    IServiceScopeFactory scopeFactory,
    IRabbitEventPublisher publisher,
    IOptions<OutboxOptions> options,
    TimeProvider timeProvider,
    ILogger<OutboxDispatcher<TContext>> logger) : BackgroundService
    where TContext : DbContext
{
    private static readonly TimeSpan CleanupInterval = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var nextCleanup = timeProvider.GetUtcNow();

        while (!stoppingToken.IsCancellationRequested)
        {
            var pause = options.Value.PollingInterval;
            try
            {
                if (await SendBatchAsync(stoppingToken).ConfigureAwait(false) == options.Value.BatchSize)
                {
                    pause = TimeSpan.Zero;
                }

                if (timeProvider.GetUtcNow() >= nextCleanup)
                {
                    await CleanUpAsync(stoppingToken).ConfigureAwait(false);
                    nextCleanup = timeProvider.GetUtcNow() + CleanupInterval;
                }
            }
            catch (Exception) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                pause = options.Value.FailurePause;
                logger.LogWarning(ex, "Events were not sent, the next attempt is in {Pause}.", pause);
            }

            await Task.Delay(pause, timeProvider, stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private async Task<int> SendBatchAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<TContext>();
        var batchSize = options.Value.BatchSize;

        return await context.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            var isSender = await context.Database
                .SqlQuery<bool>($"""SELECT pg_try_advisory_xact_lock(hashtext('OutboxMessages')) AS "Value" """)
                .SingleAsync(cancellationToken)
                .ConfigureAwait(false);
            if (!isSender)
            {
                return 0;
            }

            var messages = await context.Set<OutboxMessage>()
                .AsNoTracking()
                .Where(message => message.SentAt == null)
                .OrderBy(message => message.Sequence)
                .Take(batchSize)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            var sent = new List<Guid>(messages.Count);
            Exception? failure = null;

            foreach (var message in messages)
            {
                try
                {
                    await publisher
                        .PublishAsync(
                            new EventEnvelope(message.Id, message.Name, Encoding.UTF8.GetBytes(message.Payload), message.TraceParent),
                            cancellationToken)
                        .ConfigureAwait(false);
                    sent.Add(message.Id);
                }
                catch (Exception ex)
                {
                    failure = ex;
                    break;
                }
            }

            if (sent.Count > 0)
            {
                // Confirmed events are marked even when the service is stopping or a later event failed.
                var now = timeProvider.GetUtcNow();
                await context.Set<OutboxMessage>()
                    .Where(message => sent.Contains(message.Id))
                    .ExecuteUpdateAsync(set => set.SetProperty(message => message.SentAt, now), CancellationToken.None)
                    .ConfigureAwait(false);
                await transaction.CommitAsync(CancellationToken.None).ConfigureAwait(false);
            }

            return failure is null
                ? messages.Count
                : throw new OutboxSendException(failure);
        }).ConfigureAwait(false);
    }

    private async Task CleanUpAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<TContext>();
        var sentBefore = timeProvider.GetUtcNow() - options.Value.SentRetention;
        var handledBefore = timeProvider.GetUtcNow() - options.Value.HandledRetention;

        await context.Set<OutboxMessage>()
            .Where(message => message.SentAt < sentBefore)
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
        await context.Set<InboxMessage>()
            .Where(message => message.HandledAt < handledBefore)
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
    }
}

/// <summary>Keeps the execution strategy of the database from repeating a batch because of the broker.</summary>
internal sealed class OutboxSendException(Exception inner)
    : Exception($"The broker did not accept an event: {inner.Message}", inner);
