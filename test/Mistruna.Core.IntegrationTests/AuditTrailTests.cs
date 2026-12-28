using System.Diagnostics;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Mistruna.Core.Abstractions.Auditing;
using Mistruna.Core.Auditing;
using Mistruna.Core.Messaging.Outbox;
using Xunit;

namespace Mistruna.Core.IntegrationTests;

public sealed class AuditTrailTests(MessagingFixture fixture) : IClassFixture<MessagingFixture>, IAsyncLifetime
{
    private static readonly Guid User = Guid.NewGuid();
    private readonly string _name = $"a{Guid.NewGuid():N}";
    private ServiceProvider _provider = null!;

    public async Task InitializeAsync()
    {
        var connection = new Npgsql.NpgsqlConnectionStringBuilder(fixture.Postgres.GetConnectionString()) { Database = _name };
        _provider = new ServiceCollection()
            .AddDbContext<ShopContext>(options => options.UseNpgsql(connection.ConnectionString))
            .AddScoped<IAuditActor, Actor>()
            .AddMistrunaOutbox<ShopContext>()
            .AddMistrunaAuditing<ShopContext>("shop-service")
            .BuildServiceProvider(validateScopes: true);
        await using var scope = _provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ShopContext>().Database.EnsureCreatedAsync();
    }

    public async Task DisposeAsync() => await _provider.DisposeAsync();

    [Fact]
    public async Task Record_IsSavedWithTheChange()
    {
        using var activity = new Activity("request").SetIdFormat(ActivityIdFormat.W3C).Start();
        await InScopeAsync(async (db, trail) =>
        {
            db.Goods.Add(new Good { Id = 1 });
            trail.Record(new AuditEntry("shop.good-added")
            {
                SubjectType = "good",
                SubjectId = "1",
                Details = new Dictionary<string, string> { ["price"] = "10" }
            });
            Assert.Empty(await EntriesAsync());
            await db.SaveChangesAsync();
        });

        var entry = Assert.Single(await EntriesAsync());
        Assert.NotEqual(Guid.Empty, entry.Id);
        Assert.Equal(("shop-service", "shop.good-added", "good", "1"), (entry.Service, entry.Action, entry.SubjectType, entry.SubjectId));
        Assert.Equal((User, "10.0.0.1", null), (entry.ActorUserId, entry.IpAddress, entry.FailureCode));
        Assert.Equal(activity.TraceId.ToString(), entry.TraceId);
        Assert.Equal("10", entry.Details!["price"]);
        Assert.InRange(entry.OccurredAt, DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow);
    }

    [Fact]
    public async Task Record_IsLostWithTheChange()
    {
        await InScopeAsync(async (db, trail) =>
        {
            db.Goods.Add(new Good { Id = 1, Name = null! });
            trail.Record(new AuditEntry("shop.good-added"));
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        });

        Assert.Empty(await EntriesAsync());
    }

    [Fact]
    public async Task RecordNow_DoesNotSaveTheChangesOfTheCurrentContext()
    {
        await InScopeAsync(async (db, trail) =>
        {
            db.Goods.Add(new Good { Id = 1 });
            await trail.RecordNowAsync(new AuditEntry("shop.good-added") { FailureCode = "forbidden" });
        });

        Assert.Equal("forbidden", Assert.Single(await EntriesAsync()).FailureCode);
        await InScopeAsync(async (db, _) => Assert.Empty(await db.Goods.ToListAsync()));
    }

    [Fact]
    public async Task Entry_CanNameItsActor_AndHideTheAddress()
    {
        var other = Guid.NewGuid();
        await InScopeAsync((_, trail) => trail.RecordNowAsync(new AuditEntry("user.signed-in") { ActorUserId = other, WithoutIpAddress = true }));

        var entry = Assert.Single(await EntriesAsync());
        Assert.Equal((other, null), (entry.ActorUserId, entry.IpAddress));
    }

    [Fact]
    public async Task LongValues_AreCut_SoThatTheAuditServiceCanKeepThem()
    {
        await InScopeAsync((_, trail) => trail.RecordNowAsync(new AuditEntry("shop.good-added")
        {
            SubjectId = new string('1', 1000),
            Details = new Dictionary<string, string> { ["note"] = new string('n', 5000) }
        }));

        var entry = Assert.Single(await EntriesAsync());
        Assert.Equal((AuditLimits.Subject, AuditLimits.Detail), (entry.SubjectId!.Length, entry.Details!["note"].Length));
    }

    [Theory]
    [InlineData("")]
    [InlineData("GoodAdded")]
    [InlineData("shop.good added")]
    public async Task NameOfAnAction_MustBeStable(string action) =>
        await InScopeAsync((_, trail) =>
        {
            Assert.Throws<ArgumentException>(() => trail.Record(new AuditEntry(action)));
            return Task.CompletedTask;
        });

    private async Task InScopeAsync(Func<ShopContext, IAuditTrail, Task> act)
    {
        await using var scope = _provider.CreateAsyncScope();
        await act(scope.ServiceProvider.GetRequiredService<ShopContext>(), scope.ServiceProvider.GetRequiredService<IAuditTrail>());
    }

    private async Task<List<AuditRecorded>> EntriesAsync()
    {
        await using var scope = _provider.CreateAsyncScope();
        var messages = await scope.ServiceProvider.GetRequiredService<ShopContext>().Set<OutboxMessage>().ToListAsync();
        Assert.All(messages, message => Assert.Equal("audit.recorded.v1", message.Name));
        return messages.ConvertAll(message => JsonSerializer.Deserialize<AuditRecorded>(message.Payload, JsonSerializerOptions.Web)!);
    }

    private sealed class Actor : IAuditActor
    {
        public Guid? UserId => User;

        public string IpAddress => "10.0.0.1";
    }

    private sealed class Good
    {
        public int Id { get; init; }

        public string Name { get; init; } = "tea";
    }

    private sealed class ShopContext(DbContextOptions<ShopContext> options) : DbContext(options)
    {
        public DbSet<Good> Goods => Set<Good>();

        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.AddMistrunaMessaging();
    }
}
