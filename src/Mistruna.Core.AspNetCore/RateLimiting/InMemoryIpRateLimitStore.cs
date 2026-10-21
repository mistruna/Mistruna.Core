using System.Collections.Concurrent;

namespace Mistruna.Core.AspNetCore.RateLimiting;

internal sealed class InMemoryIpRateLimitStore
{
    private const int CleanupInterval = 256;
    private readonly ConcurrentDictionary<string, CounterEntry> _counters = new();
    private readonly TimeProvider _timeProvider;
    private int _incrementCount;

    public InMemoryIpRateLimitStore(TimeProvider? timeProvider = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    internal int CounterCount => _counters.Count;

    public IpRateLimitResult Increment(string key, TimeSpan window, int limit)
    {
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

        var retryAfter = Math.Max(
            0,
            (long)(entry.Window - (now - entry.WindowStart)).TotalSeconds);
        return new(entry.Count, limit - entry.Count, retryAfter);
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
        int Count,
        DateTimeOffset WindowStart,
        TimeSpan Window);
}

internal readonly record struct IpRateLimitResult(
    long Count,
    long Remaining,
    long RetryAfter);
