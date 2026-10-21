using System.Security.Claims;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Mistruna.Core.Monetization.Authentication.ApiKey;
using Mistruna.Core.Monetization.Idempotency;
using Moq;
using Xunit;

namespace Mistruna.Core.Tests.Monetization.Idempotency;

public class IdempotencyMiddlewareTests
{
    [Fact]
    public void Options_DefaultPolicy_CachesOnlySuccessfulResponses()
    {
        var options = new IdempotencyOptions();
        var response = new DefaultHttpContext().Response;

        response.StatusCode = StatusCodes.Status201Created;
        options.ShouldCacheResponse(response).Should().BeTrue();

        response.StatusCode = StatusCodes.Status500InternalServerError;
        options.ShouldCacheResponse(response).Should().BeFalse();
        options.ReplayHeaders.Should().BeEquivalentTo("Location", "Content-Language");
    }

    [Fact]
    public void IdempotentResponse_OldConstructor_DefaultsToNoHeaders()
    {
        var response = new IdempotentResponse(200, "application/json", []);

        response.Headers.Should().NotBeNull().And.BeEmpty();
    }

    [Fact]
    public void IdempotentResponse_OldSerializedShape_DeserializesWithEmptyHeaders()
    {
        const string oldJson =
            """{"statusCode":200,"contentType":"application/json","body":[]}""";

        var response = JsonSerializer.Deserialize<IdempotentResponse>(oldJson);

        response.Should().NotBeNull();
        response!.Headers.Should().BeEmpty();
    }

    [Fact]
    public async Task Invoke_WhenStoreReadFails_ReturnsDownstreamResponse()
    {
        var store = new Mock<IIdempotencyStore>();
        store.Setup(s => s.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("store unavailable"));
        var context = BuildContext("POST", "read-failure", "user-1");
        var middleware = new IdempotencyMiddleware(
            async httpContext => await httpContext.Response.WriteAsync("ok"),
            new IdempotencyOptions(),
            store.Object,
            NullLogger<IdempotencyMiddleware>.Instance);

        await middleware.InvokeAsync(context);

        (await ReadBodyAsync(context.Response.Body)).Should().Be("ok");
        store.Verify(
            s => s.SetAsync(
                It.IsAny<string>(),
                It.IsAny<IdempotentResponse>(),
                It.IsAny<TimeSpan>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task Invoke_WhenStoreWriteFails_ReturnsDownstreamResponse()
    {
        var store = new Mock<IIdempotencyStore>();
        store.Setup(s => s.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IdempotentResponse?)null);
        store.Setup(s => s.SetAsync(
                It.IsAny<string>(),
                It.IsAny<IdempotentResponse>(),
                It.IsAny<TimeSpan>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("store unavailable"));
        var context = BuildContext("POST", "write-failure", "user-1");
        var middleware = new IdempotencyMiddleware(
            async httpContext => await httpContext.Response.WriteAsync("created"),
            new IdempotencyOptions(),
            store.Object,
            NullLogger<IdempotencyMiddleware>.Instance);

        await middleware.InvokeAsync(context);

        (await ReadBodyAsync(context.Response.Body)).Should().Be("created");
    }

    [Fact]
    public async Task Invoke_WhenResponseIsServerError_DoesNotStoreResponse()
    {
        var store = new Mock<IIdempotencyStore>();
        store.Setup(s => s.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IdempotentResponse?)null);
        var context = BuildContext("POST", "server-error", "user-1");
        var middleware = new IdempotencyMiddleware(
            async httpContext =>
            {
                httpContext.Response.StatusCode = StatusCodes.Status500InternalServerError;
                await httpContext.Response.WriteAsync("failed");
            },
            new IdempotencyOptions(),
            store.Object,
            NullLogger<IdempotencyMiddleware>.Instance);

        await middleware.InvokeAsync(context);

        (await ReadBodyAsync(context.Response.Body)).Should().Be("failed");
        store.Verify(
            s => s.SetAsync(
                It.IsAny<string>(),
                It.IsAny<IdempotentResponse>(),
                It.IsAny<TimeSpan>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task Invoke_SuccessfulResponse_StoresAndReplaysAllowedHeadersOnly()
    {
        IdempotentResponse? captured = null;
        var store = new Mock<IIdempotencyStore>();
        store.SetupSequence(s => s.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IdempotentResponse?)null)
            .ReturnsAsync(() => captured);
        store.Setup(s => s.SetAsync(
                It.IsAny<string>(),
                It.IsAny<IdempotentResponse>(),
                It.IsAny<TimeSpan>(),
                It.IsAny<CancellationToken>()))
            .Callback<string, IdempotentResponse, TimeSpan, CancellationToken>(
                (_, response, _, _) => captured = response)
            .Returns(Task.CompletedTask);

        var options = new IdempotencyOptions();
        options.ReplayHeaders.Add("Set-Cookie");
        var first = BuildContext("POST", "headers", "user-1");
        var firstMiddleware = new IdempotencyMiddleware(
            async httpContext =>
            {
                httpContext.Response.StatusCode = StatusCodes.Status201Created;
                httpContext.Response.Headers.Location = "/resources/42";
                httpContext.Response.Headers.SetCookie = "session=secret";
                httpContext.Response.Headers.Connection = "keep-alive";
                await httpContext.Response.WriteAsync("created");
            },
            options,
            store.Object,
            NullLogger<IdempotencyMiddleware>.Instance);

        await firstMiddleware.InvokeAsync(first);

        captured.Should().NotBeNull();
        captured!.Headers.Should().ContainKey("Location");
        captured.Headers.Should().NotContainKey("Set-Cookie");
        captured.Headers.Should().NotContainKey("Connection");

        var replay = BuildContext("POST", "headers", "user-1");
        var replayMiddleware = new IdempotencyMiddleware(
            _ => throw new InvalidOperationException("downstream must not run"),
            options,
            store.Object,
            NullLogger<IdempotencyMiddleware>.Instance);

        await replayMiddleware.InvokeAsync(replay);

        replay.Response.Headers.Location.ToString().Should().Be("/resources/42");
        replay.Response.Headers.SetCookie.Should().BeEmpty();
        (await ReadBodyAsync(replay.Response.Body)).Should().Be("created");
    }

    [Fact]
    public async Task Invoke_WhenDownstreamThrows_RestoresOriginalResponseBody()
    {
        var store = new Mock<IIdempotencyStore>();
        store.Setup(s => s.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IdempotentResponse?)null);
        var context = BuildContext("POST", "downstream-error", "user-1");
        var originalBody = context.Response.Body;
        var middleware = new IdempotencyMiddleware(
            _ => throw new InvalidOperationException("downstream failure"),
            new IdempotencyOptions(),
            store.Object,
            NullLogger<IdempotencyMiddleware>.Instance);

        var action = () => middleware.InvokeAsync(context);

        await action.Should().ThrowAsync<InvalidOperationException>();
        context.Response.Body.Should().BeSameAs(originalBody);
    }

    [Fact]
    public async Task Invoke_WhenRequestIsCancelled_PropagatesCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var store = new Mock<IIdempotencyStore>();
        store.Setup(s => s.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new OperationCanceledException(cancellation.Token));
        var context = BuildContext("POST", "cancelled", "user-1");
        context.RequestAborted = cancellation.Token;
        var middleware = new IdempotencyMiddleware(
            _ => Task.CompletedTask,
            new IdempotencyOptions(),
            store.Object,
            NullLogger<IdempotencyMiddleware>.Instance);

        var action = () => middleware.InvokeAsync(context);

        await action.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task Invoke_Get_BypassesMiddleware()
    {
        var store = new Mock<IIdempotencyStore>();
        var options = new IdempotencyOptions();
        var context = BuildContext("GET", idemKey: "k1", userId: "u");
        var nextCalls = 0;

        var middleware = new IdempotencyMiddleware(_ => { nextCalls++; return Task.CompletedTask; }, options, store.Object, NullLogger<IdempotencyMiddleware>.Instance);
        await middleware.InvokeAsync(context);

        nextCalls.Should().Be(1);
        store.Verify(s => s.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Invoke_PostWithoutKey_BypassesMiddleware()
    {
        var store = new Mock<IIdempotencyStore>();
        var context = BuildContext("POST", idemKey: null, userId: "u");
        var nextCalls = 0;

        var middleware = new IdempotencyMiddleware(_ => { nextCalls++; return Task.CompletedTask; }, new IdempotencyOptions(), store.Object, NullLogger<IdempotencyMiddleware>.Instance);
        await middleware.InvokeAsync(context);

        nextCalls.Should().Be(1);
        store.Verify(s => s.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Invoke_PostWithKey_FirstCall_StoresResponse()
    {
        var store = new Mock<IIdempotencyStore>();
        store.Setup(s => s.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
             .ReturnsAsync((IdempotentResponse?)null);

        var context = BuildContext("POST", idemKey: "abc", userId: "user-1");
        var middleware = new IdempotencyMiddleware(
            async ctx =>
            {
                ctx.Response.StatusCode = 201;
                ctx.Response.ContentType = "application/json";
                await ctx.Response.Body.WriteAsync(Encoding.UTF8.GetBytes("{\"id\":1}"));
            },
            new IdempotencyOptions(),
            store.Object,
            NullLogger<IdempotencyMiddleware>.Instance);

        await middleware.InvokeAsync(context);

        store.Verify(s => s.SetAsync(
            It.Is<string>(k => k.Contains("user-1") && k.Contains("abc")),
            It.Is<IdempotentResponse>(r => r.StatusCode == 201 && r.ContentType == "application/json"),
            It.IsAny<TimeSpan>(),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Invoke_PostWithKey_RepeatCall_ReplaysStoredResponse_WithoutCallingNext()
    {
        var store = new Mock<IIdempotencyStore>();
        var stored = new IdempotentResponse(200, "application/json", Encoding.UTF8.GetBytes("{\"cached\":true}"));
        store.Setup(s => s.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
             .ReturnsAsync(stored);

        var context = BuildContext("POST", idemKey: "abc", userId: "user-1");
        context.Response.Body = new MemoryStream();

        var nextCalls = 0;
        var middleware = new IdempotencyMiddleware(_ => { nextCalls++; return Task.CompletedTask; }, new IdempotencyOptions(), store.Object, NullLogger<IdempotencyMiddleware>.Instance);

        await middleware.InvokeAsync(context);

        nextCalls.Should().Be(0);
        context.Response.StatusCode.Should().Be(200);
        context.Response.ContentType.Should().Be("application/json");

        context.Response.Body.Position = 0;
        using var reader = new StreamReader(context.Response.Body);
        var body = await reader.ReadToEndAsync();
        body.Should().Be("{\"cached\":true}");
    }

    private static DefaultHttpContext BuildContext(string method, string? idemKey, string userId)
    {
        var context = new DefaultHttpContext();
        context.Request.Method = method;
        if (idemKey is not null)
            context.Request.Headers["Idempotency-Key"] = idemKey;

        var identity = new ClaimsIdentity("ApiKey");
        identity.AddClaim(new Claim(ApiKeyClaimTypes.Subject, userId));
        context.User = new ClaimsPrincipal(identity);

        context.Response.Body = new MemoryStream();
        return context;
    }

    private static async Task<string> ReadBodyAsync(Stream body)
    {
        body.Position = 0;
        using var reader = new StreamReader(body, leaveOpen: true);
        return await reader.ReadToEndAsync();
    }
}
