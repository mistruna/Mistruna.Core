namespace Mistruna.Core.Messaging.Outbox;

/// <summary>Settings of the outbox.</summary>
public sealed class OutboxOptions
{
    /// <summary>Pause between checks for new events.</summary>
    public TimeSpan PollingInterval { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>Pause after the broker did not accept an event.</summary>
    public TimeSpan FailurePause { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>Largest number of events sent in one transaction.</summary>
    public int BatchSize { get; set; } = 50;

    /// <summary>How long sent events stay in the outbox.</summary>
    public TimeSpan SentRetention { get; set; } = TimeSpan.FromDays(7);

    /// <summary>How long handled events are remembered. A repeated delivery after that is handled again.</summary>
    public TimeSpan HandledRetention { get; set; } = TimeSpan.FromDays(30);
}
