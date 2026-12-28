using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serilog;
using Serilog.Events;
using Serilog.Formatting;
using Serilog.Formatting.Compact;
using Serilog.Formatting.Display;

namespace Mistruna.Core.Logging;

/// <summary>The same logs in every service: levels, format, request lines, correlation ids and masking of personal data.</summary>
public static class MistrunaLogging
{
    private const string ConsoleTemplate = "[{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz}] [{Level:u3}] {Message:lj}{NewLine}{Exception}";
    private const string HealthPath = "/health";

    /// <summary>
    /// A logger for the time before the host is built, for <c>Log.Logger</c>. It also writes why a service has not started.
    /// </summary>
    /// <param name="service">Name of the service, the same as in the audit: <c>catalog-service</c>.</param>
    public static Serilog.Core.Logger CreateStartupLogger(string service)
    {
        var environment = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") ?? Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT");
        return new LoggerConfiguration()
            .Common(service, environment == Environments.Development)
            .CreateLogger();
    }

    /// <summary>
    /// Serilog owns the console: readable lines in Development, one JSON object per line elsewhere. Providers registered after this call
    /// (OpenTelemetry) receive the same events. Levels are changed in <c>Serilog:MinimumLevel</c>; the section is not required.
    /// </summary>
    /// <param name="builder">The builder of the service. Call this before other logging providers are added.</param>
    /// <param name="service">Name of the service, the same as in the audit: <c>catalog-service</c>.</param>
    public static WebApplicationBuilder AddMistrunaLogging(this WebApplicationBuilder builder, string service)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(service);

        builder.Logging.ClearProviders();
        // The static logger is preserved: all hosts of a process share it, for example in tests.
        builder.Host.UseSerilog(
            (context, services, logger) => logger
                .Common(service, context.HostingEnvironment.IsDevelopment())
                .ReadFrom.Configuration(context.Configuration)
                .ReadFrom.Services(services),
            preserveStaticLogger: true,
            writeToProviders: true);
        return builder;
    }

    /// <summary>
    /// One line per request with its status and duration, and a correlation id in the logs and in the header <c>X-Correlation-ID</c>.
    /// Call it before the exception handler, so the line has the status that the caller has received.
    /// </summary>
    /// <param name="app">The application.</param>
    public static IApplicationBuilder UseMistrunaRequestLogging(this IApplicationBuilder app) => app
        .UseMiddleware<CorrelationMiddleware>()
        .UseSerilogRequestLogging(options =>
        {
            // By default the lines go to the static logger, past the levels, the sinks and the OpenTelemetry of this host.
            options.Logger = app.ApplicationServices.GetRequiredService<Serilog.ILogger>();
            options.GetLevel = LevelOf;
        });

    internal static ITextFormatter Formatter(bool development) =>
        development ? new MessageTemplateTextFormatter(ConsoleTemplate) : new RenderedCompactJsonFormatter();

    private static LoggerConfiguration Common(this LoggerConfiguration logger, string service, bool development)
    {
        logger
            .MinimumLevel.Information()
            .MinimumLevel.Override("Microsoft.AspNetCore", LogEventLevel.Warning)
            .MinimumLevel.Override("Microsoft.EntityFrameworkCore", LogEventLevel.Warning)
            .MinimumLevel.Override("System.Net.Http.HttpClient", LogEventLevel.Warning)
            .MinimumLevel.Override("Polly", LogEventLevel.Warning)
            .Enrich.FromLogContext()
            .Enrich.WithProperty("Service", service)
            .Enrich.With<PersonalDataMask>();

        // The template of the console keeps its colours; the formatter has none.
        return development
            ? logger.WriteTo.Console(outputTemplate: ConsoleTemplate)
            : logger.WriteTo.Console(Formatter(development));
    }

    /// <summary>Probes are polled all the time, so only failed ones are worth a line.</summary>
    private static LogEventLevel LevelOf(HttpContext context, double elapsed, Exception? exception)
    {
        if (exception is not null || context.Response.StatusCode >= StatusCodes.Status500InternalServerError)
        {
            return LogEventLevel.Error;
        }

        return context.Request.Path.StartsWithSegments(HealthPath) ? LogEventLevel.Verbose : LogEventLevel.Information;
    }
}
