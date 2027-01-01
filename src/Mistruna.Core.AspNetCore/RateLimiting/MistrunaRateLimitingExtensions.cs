using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Mistruna.Core.AspNetCore.RateLimiting;

/// <summary>
/// One limit of requests for every service: per user, and per address for guests. Turn it on with
/// <c>app.UseRateLimiter()</c> after <c>app.UseAuthentication()</c>. An endpoint that must not be limited has
/// <c>[DisableRateLimiting]</c>, one with a stricter limit has <c>[EnableRateLimiting(policy)]</c> besides the common one.
/// </summary>
public static class MistrunaRateLimitingExtensions
{
    private const string ErrorCode = "RATE_LIMIT_EXCEEDED";

    /// <summary>Adds the common limit with the numbers of the section <c>RateLimiting</c>.</summary>
    public static IServiceCollection AddMistrunaRateLimiting(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services
            .AddOptions<MistrunaRateLimitOptions>()
            .Bind(configuration.GetSection(MistrunaRateLimitOptions.SectionName))
            .Validate(options => options is { RequestLimit: > 0, TimeWindowSeconds: > 0 },
                "RateLimiting: RequestLimit and TimeWindowSeconds must be positive.")
            .ValidateOnStart();

        var limits = Read(configuration);
        return services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = AnswerAsync;
            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context => limits.Enabled
                ? MistrunaRateLimitPartitions.Bucket(
                    MistrunaRateLimitPartitions.VisitorOf(context), limits.RequestLimit, TimeSpan.FromSeconds(limits.TimeWindowSeconds))
                : RateLimitPartition.GetNoLimiter(string.Empty));
        });
    }

    /// <summary>
    /// Adds a stricter limit per address for the endpoints with <c>[EnableRateLimiting(policy)]</c>.
    /// It is off together with the common one.
    /// </summary>
    public static IServiceCollection AddMistrunaAddressLimit(
        this IServiceCollection services,
        IConfiguration configuration,
        string policy,
        int limit,
        TimeSpan window)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentException.ThrowIfNullOrWhiteSpace(policy);

        var isEnabled = Read(configuration).Enabled;
        return services.Configure<RateLimiterOptions>(options => options.AddPolicy(policy, context => isEnabled
            ? MistrunaRateLimitPartitions.Bucket(MistrunaRateLimitPartitions.AddressOf(context), limit, window)
            : RateLimitPartition.GetNoLimiter(string.Empty)));
    }

    private static MistrunaRateLimitOptions Read(IConfiguration configuration)
        => configuration.GetSection(MistrunaRateLimitOptions.SectionName).Get<MistrunaRateLimitOptions>() ?? new();

    private static async ValueTask AnswerAsync(OnRejectedContext rejected, CancellationToken cancellationToken)
    {
        var context = rejected.HttpContext;
        var problem = new ProblemDetails
        {
            Status = StatusCodes.Status429TooManyRequests,
            Title = "Too many requests",
            Detail = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName switch
            {
                "ru" => "Слишком много запросов подряд. Подождите немного и повторите.",
                "pl" => "Zbyt wiele żądań naraz. Poczekaj chwilę i spróbuj ponownie.",
                _ => "Too many requests at once. Wait a little and try again."
            }
        };
        problem.Extensions["errorCode"] = ErrorCode;
        problem.Extensions["traceId"] = context.TraceIdentifier;
        if (rejected.Lease.TryGetMetadata(MetadataName.RetryAfter, out var wait))
        {
            var seconds = Math.Max(1, (long)Math.Ceiling(wait.TotalSeconds));
            context.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
            problem.Extensions["retryAfterSeconds"] = seconds;
        }

        await context.Response.WriteAsJsonAsync(problem, options: null, "application/problem+json", cancellationToken);
    }
}
