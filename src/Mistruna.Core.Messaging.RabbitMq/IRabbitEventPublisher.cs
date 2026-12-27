namespace Mistruna.Core.Messaging.RabbitMq;

/// <summary>
/// Publishes integration events to <see cref="RabbitMqOptions.EventsExchange"/>. The broker drops an event that no
/// queue is subscribed to, so a new consumer has to start once before the events it needs are produced.
/// </summary>
public interface IRabbitEventPublisher
{
    /// <summary>Completes when the broker has confirmed the event, throws when it has not.</summary>
    Task PublishAsync(EventEnvelope envelope, CancellationToken cancellationToken = default);
}
