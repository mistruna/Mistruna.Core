namespace Mistruna.Core.Messaging.RabbitMq;

/// <summary>An integration event as it travels through the broker.</summary>
/// <param name="Id">Identifies the event; a repeated delivery has the same id.</param>
/// <param name="Name">Name of the event and routing key of the message.</param>
/// <param name="Body">JSON of the event.</param>
/// <param name="TraceParent">W3C trace context of the operation that produced the event.</param>
public sealed record EventEnvelope(Guid Id, string Name, ReadOnlyMemory<byte> Body, string? TraceParent = null);
