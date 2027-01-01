using System.Globalization;
using System.Net;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.RateLimiting;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Mistruna.Core.AspNetCore.RateLimiting;
using Xunit;

namespace Mistruna.Core.Tests.AspNetCore;

public sealed class MistrunaRateLimitingTests
{
    private const string Home = "198.51.100.1";

    [Fact]
    public void GlobalLimiter_PeopleBehindOneRouter_DoNotSpendTheRequestsOfEachOther()
    {
        var limiter = Limiter(("RequestLimit", "2"));

        Take(limiter, Request(Home, "first"), 3).Should().Equal(true, true, false);
        Take(limiter, Request(Home, "second"), 1).Should().Equal(true);
        Take(limiter, Request(Home), 3).Should().Equal(true, true, false);
        Take(limiter, Request("198.51.100.2"), 1).Should().Equal(true);
    }

    [Fact]
    public void GlobalLimiter_WithoutSettings_AllowsSixHundredRequests()
        => Take(Limiter(), Request(Home, "user"), 601).Count(x => x).Should().Be(600);

    [Fact]
    public void GlobalLimiter_TurnedOff_RefusesNothing()
        => Take(Limiter(("Enabled", "false"), ("RequestLimit", "1")), Request(Home), 5).Should().AllBeEquivalentTo(true);

    [Theory]
    [InlineData("2001:db8:1:2::1", "2001:db8:1:2:ffff::9", true)]
    [InlineData("2001:db8:1:2::1", "2001:db8:1:3::1", false)]
    [InlineData("::ffff:198.51.100.1", Home, true)]
    public void AddressOf_OneNetworkOfIpv6_IsOneVisitor(string first, string second, bool isSame)
        => (MistrunaRateLimitPartitions.AddressOf(Request(first)) == MistrunaRateLimitPartitions.AddressOf(Request(second)))
            .Should().Be(isSame);

    [Theory]
    [InlineData("0", "60")]
    [InlineData("100", "0")]
    public void Options_InvalidLimits_AreRejected(string limit, string seconds)
    {
        using var provider = Provider(("RequestLimit", limit), ("TimeWindowSeconds", seconds));

        var action = () => provider.GetRequiredService<IOptions<MistrunaRateLimitOptions>>().Value;

        action.Should().Throw<OptionsValidationException>();
    }

    [Theory]
    [InlineData("ru-RU", "Слишком")]
    [InlineData("pl-PL", "Zbyt")]
    [InlineData("en-US", "Too many")]
    public async Task OnRejected_SaysHowLongToWait_InTheLanguageOfTheRequest(string culture, string start)
    {
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
        using var provider = Provider(("RequestLimit", "1"));
        var options = provider.GetRequiredService<IOptions<RateLimiterOptions>>().Value;
        var context = Request(Home);
        using var body = new MemoryStream();
        context.Response.Body = body;
        options.GlobalLimiter!.AttemptAcquire(context);
        using var refused = options.GlobalLimiter.AttemptAcquire(context);

        await options.OnRejected!(new OnRejectedContext { HttpContext = context, Lease = refused }, CancellationToken.None);

        var answer = JsonDocument.Parse(body.ToArray()).RootElement;
        options.RejectionStatusCode.Should().Be(429);
        answer.GetProperty("errorCode").GetString().Should().Be("RATE_LIMIT_EXCEEDED");
        answer.GetProperty("detail").GetString().Should().StartWith(start);
        int.Parse(context.Response.Headers.RetryAfter!, CultureInfo.InvariantCulture).Should().BeInRange(1, 60);
    }

    private static PartitionedRateLimiter<HttpContext> Limiter(params (string Name, string Value)[] settings)
        => Provider(settings).GetRequiredService<IOptions<RateLimiterOptions>>().Value.GlobalLimiter!;

    private static ServiceProvider Provider(params (string Name, string Value)[] settings)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(settings.ToDictionary(x => $"RateLimiting:{x.Name}", x => (string?)x.Value))
            .Build();
        return new ServiceCollection().AddLogging().AddMistrunaRateLimiting(configuration).BuildServiceProvider();
    }

    private static bool[] Take(PartitionedRateLimiter<HttpContext> limiter, HttpContext context, int times)
        => [.. Enumerable.Range(0, times).Select(_ => limiter.AttemptAcquire(context).IsAcquired)];

    private static DefaultHttpContext Request(string address, string? user = null)
    {
        var context = new DefaultHttpContext { Connection = { RemoteIpAddress = IPAddress.Parse(address) } };
        if (user is not null)
        {
            context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("UserId", user)], "test"));
        }

        return context;
    }
}
