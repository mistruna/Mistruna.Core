using Microsoft.AspNetCore.Http;

namespace Mistruna.Core.Monetization.Idempotency;

/// <summary>
/// Configuration options for the idempotency middleware.
/// </summary>
public sealed class IdempotencyOptions
{
    /// <summary>Header name carrying the client-supplied key. Defaults to <c>Idempotency-Key</c>.</summary>
    public string HeaderName { get; set; } = "Idempotency-Key";

    /// <summary>Time-to-live for cached responses. Defaults to 24 hours.</summary>
    public TimeSpan Ttl { get; set; } = TimeSpan.FromHours(24);

    /// <summary>HTTP methods that participate in idempotency. Defaults to mutating verbs.</summary>
    public HashSet<string> Methods { get; } = new(StringComparer.OrdinalIgnoreCase) { "POST", "PUT", "PATCH", "DELETE" };

    /// <summary>Redis key prefix. Defaults to <c>idemp</c>.</summary>
    public string KeyPrefix { get; set; } = "idemp";

    /// <summary>Determines whether a completed response is stored for replay.</summary>
    public Func<HttpResponse, bool> ShouldCacheResponse { get; set; } =
        static response => response.StatusCode is >= 200 and < 300;

    /// <summary>End-to-end response headers eligible for storage and replay.</summary>
    public HashSet<string> ReplayHeaders { get; } =
        new(StringComparer.OrdinalIgnoreCase) { "Location", "Content-Language" };
}
