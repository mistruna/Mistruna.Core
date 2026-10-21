using FluentAssertions;
using Mistruna.Core.Monetization.RateLimiting.Tiered;
using Mistruna.Core.Tests.Testing;
using Xunit;

namespace Mistruna.Core.Tests.Monetization.TieredRateLimiting;

public class InMemoryQuotaStoreTests
{
    [Fact]
    public async Task IncrementAsync_FirstCall_Returns1_AndTtlEqualsWindow()
    {
        var store = new InMemoryQuotaStore();
        var window = TimeSpan.FromSeconds(60);

        var result = await store.IncrementAsync("key1", window, CancellationToken.None);

        result.Count.Should().Be(1);
        result.RetryAfter.Should().BeLessThanOrEqualTo(window);
        result.RetryAfter.Should().BeGreaterThan(TimeSpan.FromSeconds(58));
    }

    [Fact]
    public async Task IncrementAsync_RepeatedCalls_WithinWindow_Accumulate()
    {
        var store = new InMemoryQuotaStore();

        await store.IncrementAsync("key2", TimeSpan.FromSeconds(60), CancellationToken.None);
        await store.IncrementAsync("key2", TimeSpan.FromSeconds(60), CancellationToken.None);
        var result = await store.IncrementAsync("key2", TimeSpan.FromSeconds(60), CancellationToken.None);

        result.Count.Should().Be(3);
    }

    [Fact]
    public async Task IncrementAsync_DifferentKeys_AreIsolated()
    {
        var store = new InMemoryQuotaStore();

        await store.IncrementAsync("a", TimeSpan.FromSeconds(60), CancellationToken.None);
        await store.IncrementAsync("a", TimeSpan.FromSeconds(60), CancellationToken.None);
        var resultB = await store.IncrementAsync("b", TimeSpan.FromSeconds(60), CancellationToken.None);

        resultB.Count.Should().Be(1);
    }

    [Fact]
    public async Task IncrementAsync_PreCancelledToken_DoesNotMutateState()
    {
        var time = new ManualTimeProvider(DateTimeOffset.Parse("2026-07-24T12:00:00Z"));
        var store = new InMemoryQuotaStore(time);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var action = () => store.IncrementAsync(
            "cancelled",
            TimeSpan.FromMinutes(1),
            cancellation.Token);

        await action.Should().ThrowAsync<OperationCanceledException>();
        store.CounterCount.Should().Be(0);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task IncrementAsync_NonPositiveWindow_IsRejected(int seconds)
    {
        var store = new InMemoryQuotaStore();

        var action = () => store.IncrementAsync(
            "invalid-window",
            TimeSpan.FromSeconds(seconds),
            CancellationToken.None);

        await action.Should().ThrowAsync<ArgumentOutOfRangeException>();
    }

    [Fact]
    public async Task IncrementAsync_CleanupCycle_RemovesExpiredEntries()
    {
        var time = new ManualTimeProvider(DateTimeOffset.Parse("2026-07-24T12:00:00Z"));
        var store = new InMemoryQuotaStore(time);
        await store.IncrementAsync(
            "expired",
            TimeSpan.FromMinutes(1),
            CancellationToken.None);
        time.Advance(TimeSpan.FromMinutes(2));

        var increments = Enumerable.Range(0, 255)
            .Select(index => store.IncrementAsync(
                $"active-{index}",
                TimeSpan.FromHours(1),
                CancellationToken.None));
        await Task.WhenAll(increments);

        store.CounterCount.Should().Be(255);
    }

    [Fact]
    public async Task IncrementAsync_ConcurrentRefreshDuringCleanup_RetainsAllIncrements()
    {
        var time = new ManualTimeProvider(DateTimeOffset.Parse("2026-07-24T12:00:00Z"));
        var store = new InMemoryQuotaStore(time);
        await store.IncrementAsync(
            "shared",
            TimeSpan.FromSeconds(1),
            CancellationToken.None);
        time.Advance(TimeSpan.FromSeconds(2));

        for (var index = 0; index < 254; index++)
        {
            await store.IncrementAsync(
                $"filler-{index}",
                TimeSpan.FromHours(1),
                CancellationToken.None);
        }

        var refreshes = Enumerable.Range(0, 64)
            .Select(_ => Task.Run(() => store.IncrementAsync(
                "shared",
                TimeSpan.FromMinutes(1),
                CancellationToken.None)))
            .ToArray();
        await Task.WhenAll(refreshes);
        var result = await store.IncrementAsync(
            "shared",
            TimeSpan.FromMinutes(1),
            CancellationToken.None);

        result.Count.Should().Be(65);
    }
}
