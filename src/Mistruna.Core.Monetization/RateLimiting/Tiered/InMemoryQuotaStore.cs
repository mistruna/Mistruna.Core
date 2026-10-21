using System.Collections.Concurrent;

namespace Mistruna.Core.Monetization.RateLimiting.Tiered;

/// <summary>
/// In-process counter store. Used as a fallback when Redis is unavailable and as a
/// test double. Does not survive horizontal scaling or pod restarts.
/// </summary>
public sealed class InMemoryQuotaStore : IQuotaStore
{
    private const int CleanupInterval = 256;
    private readonly ConcurrentDictionary<string, CounterEntry> _counters = new();
    private readonly TimeProvider _timeProvider;
    private int _incrementCount;

    public InMemoryQuotaStore() : this(TimeProvider.System)
    {
    }

    internal InMemoryQuotaStore(TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        _timeProvider = timeProvider;
    }

    internal int CounterCount => _counters.Count;

    public Task<QuotaResult> IncrementAsync(
        string key,
        TimeSpan window,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(window, TimeSpan.Zero);

        var now = _timeProvider.GetUtcNow();
        if (Interlocked.Increment(ref _incrementCount) % CleanupInterval == 0)
        {
            RemoveExpired(now);
        }

        var entry = _counters.AddOrUpdate(
            key,
            _ => new CounterEntry(1, now, window),
            (_, existing) => now - existing.WindowStart >= existing.Window
                ? new CounterEntry(1, now, window)
                : existing with { Count = existing.Count + 1 });

        var remaining = entry.Window - (now - entry.WindowStart);
        if (remaining < TimeSpan.Zero)
        {
            remaining = TimeSpan.Zero;
        }

        return Task.FromResult(new QuotaResult(entry.Count, remaining));
    }

    private void RemoveExpired(DateTimeOffset now)
    {
        var collection =
            (ICollection<KeyValuePair<string, CounterEntry>>)_counters;
        foreach (var candidate in _counters)
        {
            if (now - candidate.Value.WindowStart >= candidate.Value.Window)
            {
                collection.Remove(candidate);
            }
        }
    }

    private readonly record struct CounterEntry(
        long Count,
        DateTimeOffset WindowStart,
        TimeSpan Window);
}
