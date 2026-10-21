using FluentAssertions;
using Mistruna.Core.AspNetCore.RateLimiting;
using Mistruna.Core.Tests.Testing;
using Xunit;

namespace Mistruna.Core.Tests.AspNetCore;

public sealed class InMemoryIpRateLimitStoreTests
{
    [Fact]
    public void Increment_RepeatedCallsWithinWindow_Accumulate()
    {
        var time = new ManualTimeProvider(DateTimeOffset.Parse("2026-07-24T12:00:00Z"));
        var store = new InMemoryIpRateLimitStore(time);

        store.Increment("client", TimeSpan.FromMinutes(1), 100);
        var result = store.Increment("client", TimeSpan.FromMinutes(1), 100);

        result.Count.Should().Be(2);
        result.Remaining.Should().Be(98);
        result.RetryAfter.Should().Be(60);
    }

    [Fact]
    public void Increment_CleanupCycle_RemovesExpiredEntries()
    {
        var time = new ManualTimeProvider(DateTimeOffset.Parse("2026-07-24T12:00:00Z"));
        var store = new InMemoryIpRateLimitStore(time);
        store.Increment("expired", TimeSpan.FromMinutes(1), 100);
        time.Advance(TimeSpan.FromMinutes(2));

        for (var index = 0; index < 255; index++)
        {
            store.Increment($"active-{index}", TimeSpan.FromHours(1), 100);
        }

        store.CounterCount.Should().Be(255);
    }

    [Fact]
    public void Increment_NonPositiveWindow_IsRejected()
    {
        var store = new InMemoryIpRateLimitStore(TimeProvider.System);

        var action = () => store.Increment("client", TimeSpan.Zero, 100);

        action.Should().Throw<ArgumentOutOfRangeException>();
    }
}
