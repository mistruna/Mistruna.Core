using System.Collections.Concurrent;
using System.Net;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Mistruna.Core.Abstractions.Persistence;
using Mistruna.Core.Caching.Redis;
using Moq;
using StackExchange.Redis;
using Xunit;

namespace Mistruna.Core.Tests.Caching.Redis;

public sealed class RedisCacheServiceTests
{
    [Fact]
    public async Task SetAsync_ThenGetAsync_ReturnsRoundtripValue()
    {
        var storage = new Dictionary<string, RedisValue>();
        var database = new Mock<IDatabase>();

        SetupStringSet(database, storage);
        SetupStringGet(database, storage);

        var connection = new Mock<IConnectionMultiplexer>();
        connection.Setup(c => c.GetDatabase(-1, null)).Returns(database.Object);

        var cache = new RedisCacheService(
            connection.Object,
            NullLogger<RedisCacheService>.Instance,
            Options.Create(new CacheOptions { KeyPrefix = "test" }));

        await cache.SetAsync("item", new CachePayload { Id = 42, Name = "alpha" });

        var result = await cache.GetAsync<CachePayload>("item");

        result.Should().NotBeNull();
        result!.Id.Should().Be(42);
        result.Name.Should().Be("alpha");
    }

    [Fact]
    public async Task ExistsAsync_ReturnsTrueWhenKeyStored()
    {
        var storage = new Dictionary<string, RedisValue> { ["test:exists"] = "\"yes\"" };
        var database = new Mock<IDatabase>();
        database
            .Setup(db => db.KeyExistsAsync(It.IsAny<RedisKey>(), It.IsAny<CommandFlags>()))
            .ReturnsAsync((RedisKey key, CommandFlags _) => storage.ContainsKey(key!));

        var connection = new Mock<IConnectionMultiplexer>();
        connection.Setup(c => c.GetDatabase(-1, null)).Returns(database.Object);

        var cache = new RedisCacheService(
            connection.Object,
            NullLogger<RedisCacheService>.Instance,
            Options.Create(new CacheOptions { KeyPrefix = "test" }));

        var exists = await cache.ExistsAsync("exists");

        exists.Should().BeTrue();
    }

    [Fact]
    public async Task GetOrCreateAsync_ConcurrentMisses_InvokeFactoryOnce()
    {
        var storage = new ConcurrentDictionary<string, RedisValue>();
        var database = new Mock<IDatabase>();
        SetupStringSet(database, storage);
        SetupStringGet(database, storage);
        var connection = new Mock<IConnectionMultiplexer>();
        connection.Setup(c => c.GetDatabase(-1, null)).Returns(database.Object);
        var cache = new RedisCacheService(
            connection.Object,
            NullLogger<RedisCacheService>.Instance,
            Options.Create(new CacheOptions { KeyPrefix = "stampede" }));
        var entered = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var factoryCalls = 0;

        async Task<CachePayload?> Factory()
        {
            Interlocked.Increment(ref factoryCalls);
            entered.TrySetResult();
            await release.Task;
            return new CachePayload { Id = 7, Name = "single" };
        }

        var first = cache.GetOrCreateAsync("item", Factory);
        await entered.Task;
        var second = cache.GetOrCreateAsync("item", Factory);
        release.SetResult();

        var results = await Task.WhenAll(first, second);

        factoryCalls.Should().Be(1);
        results.Should().HaveCount(2);
        results.Should().AllSatisfy(value => value.Should().NotBeNull());
        results.Select(value => value!.Id).Should().AllBeEquivalentTo(7);
    }

    [Fact]
    public async Task GetOrCreateAsync_FactoryFailure_ReleasesStripe()
    {
        var storage = new ConcurrentDictionary<string, RedisValue>();
        var database = new Mock<IDatabase>();
        SetupStringSet(database, storage);
        SetupStringGet(database, storage);
        var connection = new Mock<IConnectionMultiplexer>();
        connection.Setup(c => c.GetDatabase(-1, null)).Returns(database.Object);
        var cache = new RedisCacheService(
            connection.Object,
            NullLogger<RedisCacheService>.Instance,
            Options.Create(new CacheOptions { KeyPrefix = "release" }));

        Func<Task> first = async () => await cache.GetOrCreateAsync<CachePayload>(
            "item",
            () => throw new InvalidOperationException("factory failed"));
        await Assert.ThrowsAsync<InvalidOperationException>(first);

        var second = await cache.GetOrCreateAsync(
            "item",
            () => Task.FromResult<CachePayload?>(
                new CachePayload { Id = 8, Name = "recovered" }));

        second.Should().BeEquivalentTo(new CachePayload { Id = 8, Name = "recovered" });
    }

    [Fact]
    public async Task GetOrCreateAsync_CancelledWaiter_DoesNotBlockLaterCaller()
    {
        var storage = new ConcurrentDictionary<string, RedisValue>();
        var database = new Mock<IDatabase>();
        SetupStringSet(database, storage);
        SetupStringGet(database, storage);
        var connection = new Mock<IConnectionMultiplexer>();
        connection.Setup(c => c.GetDatabase(-1, null)).Returns(database.Object);
        var cache = new RedisCacheService(
            connection.Object,
            NullLogger<RedisCacheService>.Instance,
            Options.Create(new CacheOptions { KeyPrefix = "cancel" }));
        var entered = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);

        var holder = cache.GetOrCreateAsync<CachePayload>(
            "item",
            async () =>
            {
                entered.SetResult();
                await release.Task;
                throw new InvalidOperationException("leave cache empty");
            });
        await entered.Task;

        using var cancellation = new CancellationTokenSource();
        var waiter = cache.GetOrCreateAsync(
            "item",
            () => Task.FromResult<CachePayload?>(null),
            cancellationToken: cancellation.Token);
        cancellation.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => waiter);

        release.SetResult();
        await Assert.ThrowsAsync<InvalidOperationException>(() => holder);

        var recovered = await cache.GetOrCreateAsync(
            "item",
            () => Task.FromResult<CachePayload?>(
                new CachePayload { Id = 9, Name = "available" }));

        recovered.Should().NotBeNull();
    }

    [Fact]
    public async Task RemoveByPatternAsync_SkipsUnavailableServers_AndDeletesInBatches()
    {
        var database = new Mock<IDatabase>();
        var deleteBatchSizes = new List<int>();
        database
            .Setup(db => db.KeyDeleteAsync(
                It.IsAny<RedisKey[]>(),
                It.IsAny<CommandFlags>()))
            .Callback<RedisKey[], CommandFlags>((keys, _) => deleteBatchSizes.Add(keys.Length))
            .ReturnsAsync(1L);

        var activeEndpoint = new DnsEndPoint("active", 6379);
        var replicaEndpoint = new DnsEndPoint("replica", 6379);
        var disconnectedEndpoint = new DnsEndPoint("disconnected", 6379);
        var activeServer = new Mock<IServer>();
        activeServer.SetupGet(server => server.IsConnected).Returns(true);
        activeServer.SetupGet(server => server.IsReplica).Returns(false);
        var keys = Enumerable.Range(0, 501)
            .Select(index => (RedisKey)$"test:item:{index}")
            .ToArray();
        activeServer
            .Setup(server => server.KeysAsync(
                It.IsAny<int>(),
                It.IsAny<RedisValue>(),
                It.IsAny<int>(),
                It.IsAny<long>(),
                It.IsAny<int>(),
                It.IsAny<CommandFlags>()))
            .Returns(Keys(keys));
        activeServer
            .Setup(server => server.Keys(
                It.IsAny<int>(),
                It.IsAny<RedisValue>(),
                It.IsAny<int>(),
                It.IsAny<long>(),
                It.IsAny<int>(),
                It.IsAny<CommandFlags>()))
            .Returns(keys);
        var replicaServer = new Mock<IServer>();
        replicaServer.SetupGet(server => server.IsConnected).Returns(true);
        replicaServer.SetupGet(server => server.IsReplica).Returns(true);
        var disconnectedServer = new Mock<IServer>();
        disconnectedServer.SetupGet(server => server.IsConnected).Returns(false);
        disconnectedServer.SetupGet(server => server.IsReplica).Returns(false);

        var connection = new Mock<IConnectionMultiplexer>();
        connection.Setup(c => c.GetDatabase(-1, null)).Returns(database.Object);
        connection
            .Setup(c => c.GetEndPoints(It.IsAny<bool>()))
            .Returns([activeEndpoint, replicaEndpoint, disconnectedEndpoint]);
        connection.Setup(c => c.GetServer(activeEndpoint, null)).Returns(activeServer.Object);
        connection.Setup(c => c.GetServer(replicaEndpoint, null)).Returns(replicaServer.Object);
        connection.Setup(c => c.GetServer(disconnectedEndpoint, null)).Returns(disconnectedServer.Object);

        var cache = new RedisCacheService(
            connection.Object,
            NullLogger<RedisCacheService>.Instance,
            Options.Create(new CacheOptions { KeyPrefix = "test" }));

        await cache.RemoveByPatternAsync("item:*");

        deleteBatchSizes.Should().Equal(500, 1);
    }

    [Fact]
    public async Task RemoveByPatternAsync_CancellationStopsEnumeration()
    {
        var database = new Mock<IDatabase>();
        var endpoint = new DnsEndPoint("active", 6379);
        var server = new Mock<IServer>();
        server.SetupGet(value => value.IsConnected).Returns(true);
        server.SetupGet(value => value.IsReplica).Returns(false);
        server
            .Setup(value => value.KeysAsync(
                It.IsAny<int>(),
                It.IsAny<RedisValue>(),
                It.IsAny<int>(),
                It.IsAny<long>(),
                It.IsAny<int>(),
                It.IsAny<CommandFlags>()))
            .Returns(KeysThenCancel());
        var connection = new Mock<IConnectionMultiplexer>();
        connection.Setup(c => c.GetDatabase(-1, null)).Returns(database.Object);
        connection.Setup(c => c.GetEndPoints(It.IsAny<bool>())).Returns([endpoint]);
        connection.Setup(c => c.GetServer(endpoint, null)).Returns(server.Object);
        var cache = new RedisCacheService(
            connection.Object,
            NullLogger<RedisCacheService>.Instance,
            Options.Create(new CacheOptions { KeyPrefix = "test" }));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => cache.RemoveByPatternAsync("item:*", cancellation.Token));
    }

    private static void SetupStringSet(Mock<IDatabase> database, IDictionary<string, RedisValue> storage)
    {
        database
            .Setup(db => db.StringSetAsync(
                It.IsAny<RedisKey>(),
                It.IsAny<RedisValue>(),
                It.IsAny<TimeSpan?>(),
                It.IsAny<When>(),
                It.IsAny<CommandFlags>()))
            .Callback<RedisKey, RedisValue, TimeSpan?, When, CommandFlags>(
                (key, value, _, _, _) => storage[key!] = value)
            .ReturnsAsync(true);

        database
            .Setup(db => db.StringSetAsync(
                It.IsAny<RedisKey>(),
                It.IsAny<RedisValue>(),
                It.IsAny<TimeSpan?>(),
                It.IsAny<bool>(),
                It.IsAny<When>(),
                It.IsAny<CommandFlags>()))
            .Callback<RedisKey, RedisValue, TimeSpan?, bool, When, CommandFlags>(
                (key, value, _, _, _, _) => storage[key!] = value)
            .ReturnsAsync(true);
    }

    private static void SetupStringGet(Mock<IDatabase> database, IDictionary<string, RedisValue> storage)
    {
        database
            .Setup(db => db.StringGetAsync(It.IsAny<RedisKey>(), It.IsAny<CommandFlags>()))
            .ReturnsAsync((RedisKey key, CommandFlags _) =>
                storage.TryGetValue(key!, out var value) ? value : RedisValue.Null);
    }

    private static async IAsyncEnumerable<RedisKey> Keys(
        IEnumerable<RedisKey> keys)
    {
        foreach (var key in keys)
        {
            yield return key;
        }

        await Task.CompletedTask;
    }

    private static async IAsyncEnumerable<RedisKey> KeysThenCancel(
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        yield break;
    }

    private sealed class CachePayload
    {
        public int Id { get; init; }
        public string Name { get; init; } = string.Empty;
    }
}
