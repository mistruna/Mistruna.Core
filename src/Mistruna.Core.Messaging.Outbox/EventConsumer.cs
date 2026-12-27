using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Mistruna.Core.Abstractions.Events;
using Mistruna.Core.Messaging.RabbitMq;

namespace Mistruna.Core.Messaging.Outbox;

/// <summary>Handles one kind of integration events.</summary>
public interface IEventHandler<in TEvent>
    where TEvent : class
{
    /// <summary>
    /// Runs in a transaction of the context the consumer was registered with. Changes made through this context and
    /// the mark that the event is handled are committed together, so a repeated delivery changes nothing.
    /// </summary>
    Task HandleAsync(TEvent message, CancellationToken cancellationToken);
}

/// <summary>Chooses the events of a queue.</summary>
public sealed class EventSubscriptions
{
    internal Dictionary<string, Func<IServiceProvider, ReadOnlyMemory<byte>, CancellationToken, Task>> Handlers { get; } = [];

    internal List<Type> HandlerTypes { get; } = [];

    /// <summary>Sends events of this kind to the handler.</summary>
    public EventSubscriptions On<TEvent, THandler>()
        where TEvent : class
        where THandler : class, IEventHandler<TEvent>
    {
        Handlers.Add(EventNameAttribute.Of(typeof(TEvent)), (provider, body, cancellationToken) =>
        {
            var message = JsonSerializer.Deserialize<TEvent>(body.Span, JsonSerializerOptions.Web)
                ?? throw new JsonException($"The message is not a {typeof(TEvent).Name}.");
            return provider.GetRequiredService<THandler>().HandleAsync(message, cancellationToken);
        });
        HandlerTypes.Add(typeof(THandler));
        return this;
    }
}

internal static class InboxExecutor<TContext>
    where TContext : DbContext
{
    internal static async Task HandleAsync(
        IServiceProvider provider,
        string queue,
        EventEnvelope envelope,
        EventSubscriptions subscriptions,
        CancellationToken cancellationToken)
    {
        if (!subscriptions.Handlers.TryGetValue(envelope.Name, out var handler))
        {
            return; // The queue is still bound to an event that this version no longer handles.
        }

        var context = provider.GetRequiredService<TContext>();
        var now = provider.GetRequiredService<TimeProvider>().GetUtcNow();

        await context.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            context.ChangeTracker.Clear();
            await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            var isNew = await context.Database
                .ExecuteSqlAsync(
                    $"""
                    INSERT INTO "InboxMessages" ("MessageId", "Queue", "HandledAt") VALUES ({envelope.Id}, {queue}, {now})
                    ON CONFLICT DO NOTHING
                    """,
                    cancellationToken)
                .ConfigureAwait(false) == 1;

            if (isNew)
            {
                await handler(provider, envelope.Body, cancellationToken).ConfigureAwait(false);
                await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
        }).ConfigureAwait(false);
    }
}
