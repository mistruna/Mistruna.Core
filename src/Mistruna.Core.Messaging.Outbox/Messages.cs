namespace Mistruna.Core.Messaging.Outbox;

/// <summary>An event saved together with the data it is about and waiting to be sent.</summary>
public sealed class OutboxMessage
{
    /// <summary>Identifies the event for its consumers.</summary>
    public Guid Id { get; init; }

    /// <summary>Order in which the events were saved.</summary>
    public long Sequence { get; init; }

    /// <summary>Name of the event.</summary>
    public required string Name { get; init; }

    /// <summary>JSON of the event.</summary>
    public required string Payload { get; init; }

    /// <summary>W3C trace context of the operation that produced the event.</summary>
    public string? TraceParent { get; init; }

    /// <summary>When the event was produced.</summary>
    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>When the broker confirmed the event.</summary>
    public DateTimeOffset? SentAt { get; init; }
}

/// <summary>An event that a queue has already handled.</summary>
public sealed class InboxMessage
{
    /// <summary>Id of the event.</summary>
    public Guid MessageId { get; init; }

    /// <summary>Queue that handled the event.</summary>
    public required string Queue { get; init; }

    /// <summary>When the event was handled.</summary>
    public DateTimeOffset HandledAt { get; init; }
}
