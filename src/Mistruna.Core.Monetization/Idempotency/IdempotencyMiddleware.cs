using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Mistruna.Core.Monetization.Authentication.ApiKey;

namespace Mistruna.Core.Monetization.Idempotency;

/// <summary>
/// Intercepts mutating requests that carry an <c>Idempotency-Key</c> header.
/// </summary>
public sealed class IdempotencyMiddleware
{
    private static readonly HashSet<string> NonReplayableHeaders =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "Alt-Svc",
            "Authentication-Info",
            "Connection",
            "Content-Length",
            "Content-Type",
            "Date",
            "Keep-Alive",
            "Proxy-Authenticate",
            "Proxy-Authorization",
            "Proxy-Connection",
            "Server",
            "Set-Cookie",
            "TE",
            "Trailer",
            "Transfer-Encoding",
            "Upgrade",
            "WWW-Authenticate"
        };

    private readonly RequestDelegate next;
    private readonly IdempotencyOptions options;
    private readonly IIdempotencyStore store;
    private readonly ILogger<IdempotencyMiddleware> logger;

    public IdempotencyMiddleware(
        RequestDelegate next,
        IdempotencyOptions options,
        IIdempotencyStore store,
        ILogger<IdempotencyMiddleware> logger)
    {
        ArgumentNullException.ThrowIfNull(next);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(options.ShouldCacheResponse);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(logger);

        this.next = next;
        this.options = options;
        this.store = store;
        this.logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        if (!options.Methods.Contains(context.Request.Method)
            || !context.Request.Headers.TryGetValue(options.HeaderName, out var idemKeyValue)
            || string.IsNullOrWhiteSpace(idemKeyValue))
        {
            await next(context);
            return;
        }

        context.RequestAborted.ThrowIfCancellationRequested();

        var userId = context.User.FindFirst(ApiKeyClaimTypes.Subject)?.Value
                     ?? context.User.Identity?.Name
                     ?? "anonymous";
        var storeKey = $"{options.KeyPrefix}:{userId}:{idemKeyValue}";

        IdempotentResponse? cached;
        try
        {
            cached = await store.GetAsync(storeKey, context.RequestAborted);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogWarning(
                exception,
                "Idempotency store read failed for key {Key}; continuing without idempotency",
                storeKey);
            await next(context);
            return;
        }

        if (cached is not null)
        {
            logger.LogDebug("Idempotent replay for key {Key}", storeKey);
            Replay(context.Response, cached);
            await context.Response.Body.WriteAsync(cached.Body, context.RequestAborted);
            return;
        }

        var originalBody = context.Response.Body;
        using var buffer = new MemoryStream();
        context.Response.Body = buffer;

        try
        {
            await next(context);

            var bodyBytes = buffer.ToArray();
            buffer.Position = 0;
            await buffer.CopyToAsync(originalBody, context.RequestAborted);

            if (!options.ShouldCacheResponse(context.Response))
            {
                return;
            }

            var snapshot = new IdempotentResponse(
                context.Response.StatusCode,
                context.Response.ContentType,
                bodyBytes)
            {
                Headers = CaptureHeaders(context.Response)
            };

            try
            {
                await store.SetAsync(storeKey, snapshot, options.Ttl, context.RequestAborted);
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                logger.LogWarning(
                    exception,
                    "Idempotency store write failed for key {Key}; response was not cached",
                    storeKey);
            }
        }
        finally
        {
            context.Response.Body = originalBody;
        }
    }

    private IReadOnlyDictionary<string, string[]> CaptureHeaders(HttpResponse response) =>
        response.Headers
            .Where(header =>
                options.ReplayHeaders.Contains(header.Key)
                && !NonReplayableHeaders.Contains(header.Key))
            .ToDictionary(
                static header => header.Key,
                static header => header.Value
                    .Where(value => value is not null)
                    .Select(value => value!)
                    .ToArray(),
                StringComparer.OrdinalIgnoreCase);

    private void Replay(HttpResponse response, IdempotentResponse cached)
    {
        response.StatusCode = cached.StatusCode;
        if (cached.ContentType is not null)
        {
            response.ContentType = cached.ContentType;
        }

        if (cached.Headers is null)
        {
            return;
        }

        foreach (var header in cached.Headers)
        {
            if (options.ReplayHeaders.Contains(header.Key)
                && !NonReplayableHeaders.Contains(header.Key))
            {
                response.Headers[header.Key] = header.Value;
            }
        }
    }
}
