using System.Diagnostics;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Mistruna.Core.Abstractions.Events;

namespace Mistruna.Core.Messaging.Outbox;

/// <summary>Collects events that must be sent only if the current changes are saved.</summary>
public interface IEventOutbox
{
    /// <summary>
    /// Adds the event to the current context. It is saved by the next <c>SaveChanges</c> and sent after the commit.
    /// The event class needs <see cref="EventNameAttribute"/>.
    /// </summary>
    void Add<TEvent>(TEvent message)
        where TEvent : class;
}

/// <inheritdoc />
public sealed class EventOutbox<TContext>(TContext context, TimeProvider timeProvider) : IEventOutbox
    where TContext : DbContext
{
    /// <inheritdoc />
    public void Add<TEvent>(TEvent message)
        where TEvent : class
    {
        ArgumentNullException.ThrowIfNull(message);

        context.Set<OutboxMessage>().Add(new OutboxMessage
        {
            Id = Guid.CreateVersion7(),
            Name = EventNameAttribute.Of(typeof(TEvent)),
            Payload = JsonSerializer.Serialize(message, JsonSerializerOptions.Web),
            TraceParent = Activity.Current?.Id,
            CreatedAt = timeProvider.GetUtcNow()
        });
    }
}
