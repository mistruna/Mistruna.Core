using System.Buffers;
using System.Diagnostics;
using Microsoft.AspNetCore.Http;
using Serilog.Context;

namespace Mistruna.Core.Logging;

/// <summary>
/// Gives every request an id for its lines in the logs. The id of the caller is kept if it is short and plain, otherwise the id of the
/// trace is used, so the logs and the traces of one request are found by the same value.
/// </summary>
internal sealed class CorrelationMiddleware(RequestDelegate next)
{
    private const string HeaderName = "X-Correlation-ID";
    private const int MaxLength = 64;

    private static readonly SearchValues<char> Allowed =
        SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_.:");

    public async Task InvokeAsync(HttpContext context)
    {
        var sent = context.Request.Headers[HeaderName].ToString();
        var correlationId = IsPlain(sent) ? sent : Activity.Current?.TraceId.ToString() ?? context.TraceIdentifier;
        context.Response.Headers[HeaderName] = correlationId;

        using (LogContext.PushProperty("CorrelationId", correlationId))
        {
            await next(context);
        }
    }

    private static bool IsPlain(string value) => value.Length is > 0 and <= MaxLength && !value.AsSpan().ContainsAnyExcept(Allowed);
}
