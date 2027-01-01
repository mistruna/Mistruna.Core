using System.Net;
using System.Net.Sockets;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Http;

namespace Mistruna.Core.AspNetCore.RateLimiting;

/// <summary>Building blocks for the common limit and for stricter ones of single endpoints.</summary>
public static class MistrunaRateLimitPartitions
{
    private const string UserIdClaim = "UserId";

    /// <summary>The spent requests come back in so many parts of the window, so nobody waits for the whole of it.</summary>
    private const int Parts = 6;

    private const int NetworkBytes = 8;

    /// <summary>A store of <paramref name="limit"/> requests that fills up again evenly during the window.</summary>
    public static RateLimitPartition<string> Bucket(string key, int limit, TimeSpan window)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(window, TimeSpan.Zero);

        var part = Math.Max(1, limit / Parts);
        return RateLimitPartition.GetTokenBucketLimiter(key, _ => new TokenBucketRateLimiterOptions
        {
            TokenLimit = limit,
            TokensPerPeriod = part,
            ReplenishmentPeriod = window * part / limit
        });
    }

    /// <summary>The account of a signed-in user, the address of a guest.</summary>
    public static string VisitorOf(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.User.FindFirst(UserIdClaim)?.Value ?? AddressOf(context);
    }

    /// <summary>A home gets a whole /64 network of IPv6, so all its addresses are one visitor.</summary>
    public static string AddressOf(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Connection.RemoteIpAddress switch
        {
            null => string.Empty,
            { AddressFamily: AddressFamily.InterNetworkV6, IsIPv4MappedToIPv6: false } address
                => new IPAddress([.. address.GetAddressBytes().AsSpan(0, NetworkBytes), .. new byte[NetworkBytes]]).ToString(),
            var address => address.MapToIPv4().ToString()
        };
    }
}
