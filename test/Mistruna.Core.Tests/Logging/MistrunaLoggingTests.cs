using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Mistruna.Core.Logging;
using Serilog.Core;
using Serilog.Events;
using Serilog.Parsing;
using Xunit;

namespace Mistruna.Core.Tests.Logging;

public sealed class MistrunaLoggingTests : IAsyncLifetime
{
    private const string Header = "X-Correlation-ID";

    private readonly Collected _logs = new();
    private WebApplication _app = null!;
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        _app = Build();
        await _app.StartAsync();
        _client = _app.GetTestClient();
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _app.DisposeAsync();
    }

    [Fact]
    public async Task A_request_is_one_line_that_names_the_service_and_the_correlation_id()
    {
        var response = await _client.GetAsync("/ok?secret=1");

        var line = Requests().Should().ContainSingle().Subject;
        line.Level.Should().Be(LogEventLevel.Information);
        Text(line, "Service").Should().Be("test-service");
        Text(line, "RequestPath").Should().Be("/ok");
        Text(line, "CorrelationId").Should().Be(response.Headers.GetValues(Header).Single());
        line.RenderMessage().Should().NotContain("secret");
    }

    [Theory]
    [InlineData("/health")]
    [InlineData("/health/ready")]
    public async Task Probes_are_not_logged(string path)
    {
        await _client.GetAsync(path);

        Requests().Should().BeEmpty();
    }

    [Fact]
    public async Task A_failed_probe_is_logged()
    {
        await _client.GetAsync("/health/broken");

        Requests().Should().ContainSingle().Which.Level.Should().Be(LogEventLevel.Error);
    }

    [Fact]
    public async Task A_failure_of_the_server_is_an_error()
    {
        await _client.GetAsync("/broken");

        Requests().Should().ContainSingle().Which.Level.Should().Be(LogEventLevel.Error);
    }

    [Fact]
    public async Task The_correlation_id_of_the_caller_is_kept()
    {
        var response = await SendAsync("order-42_a.b");

        response.Headers.GetValues(Header).Should().Equal("order-42_a.b");
        Text(Requests().Single(), "CorrelationId").Should().Be("order-42_a.b");
    }

    [Theory]
    [InlineData("two words")]
    [InlineData("<script>")]
    [InlineData("12345678901234567890123456789012345678901234567890123456789012345")]
    public async Task A_correlation_id_that_could_spoil_the_logs_is_replaced(string sent)
    {
        var response = await SendAsync(sent);

        response.Headers.GetValues(Header).Single().Should().NotBe(sent).And.NotBeEmpty();
    }

    [Fact]
    public async Task Without_a_correlation_id_the_id_of_the_trace_is_used()
    {
        using var activity = new Activity("caller").SetIdFormat(ActivityIdFormat.W3C).Start();

        var context = new DefaultHttpContext();
        await new CorrelationMiddleware(_ => Task.CompletedTask).InvokeAsync(context);

        context.Response.Headers[Header].ToString().Should().Be(activity.TraceId.ToString());
    }

    [Fact]
    public void Personal_data_and_secrets_are_masked()
    {
        Logger("Service").LogInformation("Sign-in of {Email} with {password} and {AccessToken}, account {UserId}", "a@b.by", "123", "abc", 7);

        var line = _logs.Events.Single(e => e.MessageTemplate.Text.StartsWith("Sign-in"));
        line.RenderMessage().Should().NotContain("a@b.by").And.NotContain("123").And.NotContain("abc").And.EndWith("account 7");
    }

    [Fact]
    public void Noise_of_the_frameworks_is_left_out()
    {
        Logger("Microsoft.EntityFrameworkCore.Database.Command").LogInformation("noise");
        Logger("Microsoft.EntityFrameworkCore.Database.Command").LogWarning("slow");
        Logger("Mistruna.Something").LogDebug("detail");

        _logs.Events.Select(e => e.MessageTemplate.Text).Should().Contain("slow").And.NotContain(["noise", "detail"]);
    }

    [Fact]
    public async Task Levels_can_be_changed_by_the_configuration()
    {
        await using var app = Build(("Serilog:MinimumLevel:Override:Microsoft.EntityFrameworkCore", "Information"));

        app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Microsoft.EntityFrameworkCore.X").LogInformation("wanted");

        _logs.Events.Should().Contain(e => e.MessageTemplate.Text == "wanted");
    }

    [Fact]
    public void Outside_development_a_line_is_one_json_object()
    {
        var line = new LogEvent(DateTimeOffset.UnixEpoch, LogEventLevel.Error, new InvalidOperationException("two\nlines"),
            new MessageTemplateParser().Parse("Broken {Id}"), [new LogEventProperty("Id", new ScalarValue(5))]);
        using var json = new StringWriter();
        using var text = new StringWriter();

        MistrunaLogging.Formatter(development: false).Format(line, json);
        MistrunaLogging.Formatter(development: true).Format(line, text);

        json.ToString().TrimEnd().Should().NotContain("\n");
        JsonDocument.Parse(json.ToString()).RootElement.GetProperty("@m").GetString().Should().Be("Broken 5");
        text.ToString().Should().Contain("[ERR] Broken 5");
    }

    private WebApplication Build(params (string Key, string Value)[] settings)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(settings.ToDictionary(s => s.Key, s => (string?)s.Value));
        builder.Services.AddSingleton<ILogEventSink>(_logs);
        builder.AddMistrunaLogging("test-service");

        var app = builder.Build();
        app.UseMistrunaRequestLogging();
        app.MapGet("/ok", () => "ok");
        app.MapGet("/health", () => "ok");
        app.MapGet("/health/ready", () => "ok");
        app.MapGet("/health/broken", () => Results.StatusCode(503));
        app.MapGet("/broken", () => Results.StatusCode(500));
        return app;
    }

    private Task<HttpResponseMessage> SendAsync(string correlationId)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/ok");
        request.Headers.TryAddWithoutValidation(Header, correlationId);
        return _client.SendAsync(request);
    }

    private Microsoft.Extensions.Logging.ILogger Logger(string category) =>
        _app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(category);

    private List<LogEvent> Requests() => _logs.Events.Where(e => e.Properties.ContainsKey("RequestPath") && e.Properties.ContainsKey("Elapsed")).ToList();

    private static string? Text(LogEvent line, string property) => (line.Properties[property] as ScalarValue)?.Value?.ToString();

    private sealed class Collected : ILogEventSink
    {
        public ConcurrentQueue<LogEvent> Events { get; } = new();

        public void Emit(LogEvent logEvent) => Events.Enqueue(logEvent);
    }
}
