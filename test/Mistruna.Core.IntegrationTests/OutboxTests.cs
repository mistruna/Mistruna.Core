using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Mistruna.Core.Abstractions.Events;
using Mistruna.Core.Messaging.Outbox;
using Mistruna.Core.Messaging.RabbitMq;
using Mistruna.Core.Messaging.RabbitMq.DependencyInjection;
using RabbitMQ.Client;
using Xunit;

namespace Mistruna.Core.IntegrationTests;

public sealed class OutboxTests(MessagingFixture fixture) : IClassFixture<MessagingFixture>, IAsyncLifetime
{
    private readonly string _name = $"t{Guid.NewGuid():N}";
    private readonly List<IHost> _hosts = [];
    private BrokerLink _link = null!;

    public async Task InitializeAsync()
    {
        _link = new BrokerLink(fixture.Rabbit.GetMappedPublicPort(5672));
        _link.Connect();
        await using var db = NewContext();
        await db.Database.EnsureCreatedAsync();
    }

    public async Task DisposeAsync()
    {
        foreach (var host in _hosts)
        {
            await host.StopAsync();
            host.Dispose();
        }

        _link.Dispose();
    }

    [Fact]
    public async Task Event_IsHandled_AfterItsTransactionIsCommitted()
    {
        var host = await StartAsync();

        var id = await AddOrderAsync(host, "committed");

        await EventuallyAsync(async () => Assert.Equal(["committed"], await ReceivedAsync()));
        await using var db = NewContext();
        await EventuallyAsync(async () => Assert.NotNull((await NewContext().Set<OutboxMessage>().SingleAsync()).SentAt));
        Assert.Equal(id, (await db.Orders.SingleAsync()).Id);
    }

    [Fact]
    public async Task Event_OfARolledBackTransaction_IsNeverSent()
    {
        var host = await StartAsync();

        await using (var scope = host.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TestContext>();
            await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                await using var transaction = await db.Database.BeginTransactionAsync();
                scope.ServiceProvider.GetRequiredService<IEventOutbox>().Add(new OrderPlaced("rolled back"));
                await db.SaveChangesAsync();
                await transaction.RollbackAsync();
            });
        }

        await AddOrderAsync(host, "next");

        await EventuallyAsync(async () => Assert.Equal(["next"], await ReceivedAsync()));
    }

    [Fact]
    public async Task Events_SavedWhileTheBrokerIsDown_ArriveInOrder_WhenItIsBack()
    {
        var host = await StartAsync();
        await AddOrderAsync(host, "before");
        await EventuallyAsync(async () => Assert.Single(await ReceivedAsync()));

        _link.Cut();
        await AddOrderAsync(host, "during 1");
        await AddOrderAsync(host, "during 2");
        await Task.Delay(500);
        Assert.Single(await ReceivedAsync());
        _link.Connect();

        await EventuallyAsync(async () => Assert.Equal(["before", "during 1", "during 2"], await ReceivedAsync()));
    }

    [Fact]
    public async Task Service_StartsWithoutTheBroker()
    {
        await (await StartAsync()).StopAsync(); // The queue exists since the first start.
        _link.Cut();
        var host = await StartAsync(waitForConsumer: false);
        await AddOrderAsync(host, "early");
        _link.Connect();

        await EventuallyAsync(async () => Assert.Equal(["early"], await ReceivedAsync()));
    }

    [Fact]
    public async Task Event_DeliveredTwice_IsHandledOnce()
    {
        var host = await StartAsync();
        var publisher = host.Services.GetRequiredService<IRabbitEventPublisher>();
        var envelope = Envelope(new OrderPlaced("twice"));

        await publisher.PublishAsync(envelope);
        await publisher.PublishAsync(envelope);
        await publisher.PublishAsync(Envelope(new OrderPlaced("last")));

        await EventuallyAsync(async () => Assert.Equal(["twice", "last"], await ReceivedAsync()));
    }

    [Fact]
    public async Task FailedHandling_IsRetried_AndLeavesNoPartialChanges()
    {
        var host = await StartAsync();

        await AddOrderAsync(host, "fail:2");

        await EventuallyAsync(async () => Assert.Equal(["fail:2"], await ReceivedAsync()));
        Assert.Equal(3, host.Services.GetRequiredService<Attempts>().Count);
    }

    [Fact]
    public async Task Event_ThatAlwaysFails_GoesToTheDeadQueue_AndDoesNotBlockOthers()
    {
        var host = await StartAsync();

        await AddOrderAsync(host, "fail:100");
        await AddOrderAsync(host, "good");

        await EventuallyAsync(async () => Assert.Equal(["good"], await ReceivedAsync()));
        await using var connection = await BrokerAsync();
        await using var channel = await connection.CreateChannelAsync();
        await EventuallyAsync(async () =>
        {
            var dead = await channel.BasicGetAsync($"{_name}.dead", autoAck: true);
            Assert.NotNull(dead);
            Assert.Contains("fail:100", Encoding.UTF8.GetString(dead.Body.Span));
        });
    }

    [Fact]
    public async Task TwoInstances_SendEachEventOnce()
    {
        var first = await StartAsync(consume: false);
        await StartAsync(consume: false);
        await using var connection = await BrokerAsync();
        await using var channel = await connection.CreateChannelAsync();
        await channel.ExchangeDeclareAsync(_name, ExchangeType.Topic, durable: true);
        await channel.QueueDeclareAsync($"{_name}.count", durable: false, exclusive: true, autoDelete: true);
        await channel.QueueBindAsync($"{_name}.count", _name, "#");

        await Parallel.ForEachAsync(
            Enumerable.Range(0, 200),
            new ParallelOptions { MaxDegreeOfParallelism = 20 },
            async (i, _) => await AddOrderAsync(first, $"{i}"));

        await EventuallyAsync(async () =>
            Assert.False(await NewContext().Set<OutboxMessage>().AnyAsync(message => message.SentAt == null)));
        Assert.Equal(200u, await channel.MessageCountAsync($"{_name}.count"));
    }

    [Fact]
    public async Task TwoInstances_KeepTheOrderOfEvents()
    {
        var hosts = new[] { await StartAsync(), await StartAsync(waitForConsumer: false) };
        var texts = Enumerable.Range(0, 100).Select(i => $"{i}").ToArray();

        foreach (var (index, text) in texts.Index())
        {
            await AddOrderAsync(hosts[index % 2], text);
        }

        await EventuallyAsync(async () => Assert.Equal(texts.Length, (await ReceivedAsync()).Length));
        Assert.Equal(texts, await ReceivedAsync());
    }

    [Fact]
    public void Event_WithoutAName_IsRejected()
    {
        using var db = NewContext();

        Assert.Throws<InvalidOperationException>(() => new EventOutbox<TestContext>(db, TimeProvider.System).Add(new Unnamed()));
    }

    private async Task<IHost> StartAsync(bool consume = true, bool waitForConsumer = true)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["RabbitMq:HostName"] = "127.0.0.1",
            ["RabbitMq:Port"] = _link.Port.ToString(),
            ["RabbitMq:EventsExchange"] = _name,
            ["RabbitMq:ReconnectDelay"] = "00:00:00.2",
            ["RabbitMq:RetryDelays:0"] = "00:00:00.05",
            ["RabbitMq:RetryDelays:1"] = "00:00:00.05"
        });
        builder.Services.AddLogging();
        builder.Services.AddSingleton<Attempts>();
        builder.Services.AddDbContext<TestContext>(options => options.UseNpgsql(ConnectionString, npgsql => npgsql.EnableRetryOnFailure()));
        builder.Services.AddMistrunaRabbitMq(builder.Configuration);
        builder.Services.AddMistrunaOutbox<TestContext>(options => options.PollingInterval = TimeSpan.FromMilliseconds(50));
        if (consume)
        {
            builder.Services.AddMistrunaEventConsumer<TestContext>(_name, events => events.On<OrderPlaced, OrderPlacedHandler>());
        }

        var host = builder.Build();
        _hosts.Add(host);
        await host.StartAsync();
        if (consume && waitForConsumer)
        {
            await WaitForConsumerAsync();
        }

        return host;
    }

    /// <summary>The broker drops events that no queue is subscribed to.</summary>
    private async Task WaitForConsumerAsync()
    {
        await using var connection = await BrokerAsync();
        await EventuallyAsync(async () =>
        {
            await using var channel = await connection.CreateChannelAsync();
            try
            {
                Assert.Equal(1u, await channel.ConsumerCountAsync(_name));
            }
            catch (RabbitMQ.Client.Exceptions.OperationInterruptedException)
            {
                Assert.Fail("The queue does not exist yet.");
            }
        });
    }

    private static async Task<Guid> AddOrderAsync(IHost host, string text)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TestContext>();
        var order = new Order { Id = Guid.CreateVersion7(), Text = text };
        db.Orders.Add(order);
        scope.ServiceProvider.GetRequiredService<IEventOutbox>().Add(new OrderPlaced(text));
        await db.SaveChangesAsync();
        return order.Id;
    }

    private async Task<string[]> ReceivedAsync()
    {
        await using var db = NewContext();
        return await db.Received.OrderBy(received => received.Id).Select(received => received.Text).ToArrayAsync();
    }

    private static async Task EventuallyAsync(Func<Task> assert)
    {
        var deadline = DateTime.UtcNow.AddSeconds(90); // Reached only by a failing test, a CI server can be slow.
        while (true)
        {
            try
            {
                await assert();
                return;
            }
            catch (Xunit.Sdk.XunitException) when (DateTime.UtcNow < deadline)
            {
                await Task.Delay(50);
            }
        }
    }

    private static EventEnvelope Envelope(OrderPlaced message) =>
        new(Guid.CreateVersion7(), "test.order-placed.v1", JsonSerializer.SerializeToUtf8Bytes(message, JsonSerializerOptions.Web));

    private Task<IConnection> BrokerAsync() =>
        new ConnectionFactory { Uri = new Uri(fixture.Rabbit.GetConnectionString()) }.CreateConnectionAsync();

    private string ConnectionString =>
        new Npgsql.NpgsqlConnectionStringBuilder(fixture.Postgres.GetConnectionString()) { Database = _name }.ConnectionString;

    private TestContext NewContext() => new(new DbContextOptionsBuilder<TestContext>().UseNpgsql(ConnectionString).Options);

    [EventName("test.order-placed.v1")]
    private sealed record OrderPlaced(string Text);

    private sealed record Unnamed;

    private sealed class Attempts
    {
        public int Count;
    }

    private sealed class OrderPlacedHandler(TestContext db, Attempts attempts) : IEventHandler<OrderPlaced>
    {
        public async Task HandleAsync(OrderPlaced message, CancellationToken cancellationToken)
        {
            db.Received.Add(new Received { Text = message.Text });
            await db.SaveChangesAsync(cancellationToken);

            var failures = message.Text.StartsWith("fail:", StringComparison.Ordinal) ? int.Parse(message.Text[5..]) : 0;
            if (Interlocked.Increment(ref attempts.Count) <= failures)
            {
                throw new InvalidOperationException("The handler fails.");
            }
        }
    }

    private sealed class Order
    {
        public Guid Id { get; init; }

        public required string Text { get; init; }
    }

    private sealed class Received
    {
        public int Id { get; init; }

        public required string Text { get; init; }
    }

    private sealed class TestContext(DbContextOptions<TestContext> options) : DbContext(options)
    {
        public DbSet<Order> Orders => Set<Order>();

        public DbSet<Received> Received => Set<Received>();

        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.AddMistrunaMessaging();
    }
}
