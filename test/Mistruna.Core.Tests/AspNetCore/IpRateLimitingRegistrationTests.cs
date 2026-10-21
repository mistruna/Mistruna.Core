using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Mistruna.Core.AspNetCore.RateLimiting;
using Xunit;

namespace Mistruna.Core.Tests.AspNetCore;

public sealed class IpRateLimitingRegistrationTests
{
    [Theory]
    [InlineData(0, 60)]
    [InlineData(100, 0)]
    public void AddMistrunaIpRateLimiting_InvalidLimits_AreRejected(
        int requestsPerWindow,
        int windowSeconds)
    {
        var services = new ServiceCollection();
        services.AddMistrunaIpRateLimiting(options =>
        {
            options.RequestsPerWindow = requestsPerWindow;
            options.WindowSeconds = windowSeconds;
        });
        using var provider = services.BuildServiceProvider();

        var action = () =>
            provider.GetRequiredService<IOptions<MistrunaIpRateLimitOptions>>().Value;

        action.Should().Throw<OptionsValidationException>();
    }
}
