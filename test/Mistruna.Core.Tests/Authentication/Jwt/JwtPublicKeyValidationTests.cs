using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using Mistruna.Core.AspNetCore.Authentication;
using Xunit;

namespace Mistruna.Core.Tests.Authentication.Jwt;

/// <summary>Runs an issuer that publishes its public key and an API that validates tokens with it.</summary>
public sealed class JwtPublicKeyValidationTests : IAsyncLifetime
{
    private const string SharedKey = "0123456789abcdef0123456789abcdef0123456789abcdef";

    private readonly ECDsaSecurityKey _key = NewKey();
    private WebApplication _issuer = null!;

    public async Task InitializeAsync()
    {
        _issuer = Build([]);
        _issuer.MapGet("/.well-known/openid-configuration", (HttpRequest request) =>
            Results.Json(new { issuer = "Mistruna", jwks_uri = $"http://{request.Host}/.well-known/jwks.json" }));
        _issuer.MapGet("/.well-known/jwks.json", () =>
        {
            var point = _key.ECDsa.ExportParameters(false).Q;
            var key = new
            {
                kty = "EC",
                crv = "P-256",
                kid = _key.KeyId,
                use = "sig",
                alg = "ES256",
                x = Base64UrlEncoder.Encode(point.X),
                y = Base64UrlEncoder.Encode(point.Y)
            };
            return Results.Json(new { keys = new[] { key } });
        });
        await _issuer.StartAsync();
    }

    public async Task DisposeAsync() => await _issuer.DisposeAsync();

    [Fact]
    public async Task PublicKeyOnly_AcceptsTokensOfTheIssuerAndNoOthers()
    {
        await using var api = await StartApiAsync(sharedKey: null);

        (await CallAsync(api, Sign(_key))).Should().Be(HttpStatusCode.OK);
        (await CallAsync(api, Sign(NewKey()))).Should().Be(HttpStatusCode.Unauthorized);
        (await CallAsync(api, Sign(Shared(SharedKey)))).Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task PublicKeyAndSharedKey_AcceptBothSignatures()
    {
        await using var api = await StartApiAsync(SharedKey);

        (await CallAsync(api, Sign(_key))).Should().Be(HttpStatusCode.OK);
        (await CallAsync(api, Sign(Shared(SharedKey)))).Should().Be(HttpStatusCode.OK);
        (await CallAsync(api, Sign(Shared(new string('x', 48))))).Should().Be(HttpStatusCode.Unauthorized);
    }

    private async Task<WebApplication> StartApiAsync(string? sharedKey)
    {
        var api = Build(new Dictionary<string, string?>
        {
            ["Jwt:Key"] = sharedKey,
            ["Jwt:MetadataAddress"] = $"{_issuer.Urls.First()}/.well-known/openid-configuration",
            ["Jwt:RequireHttpsMetadata"] = "false"
        });
        api.UseAuthentication();
        api.UseAuthorization();
        api.MapGet("/secured", () => "ok").RequireAuthorization();
        await api.StartAsync();
        return api;
    }

    private static WebApplication Build(Dictionary<string, string?> settings)
    {
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        builder.WebHost.UseKestrelCore().UseUrls("http://127.0.0.1:0");
        builder.Configuration.AddInMemoryCollection(settings);
        builder.Services.AddLogging().AddRouting();

        if (settings.Count > 0)
        {
            builder.Services.AddMistrunaJwtAuthorization(builder.Configuration);
        }

        return builder.Build();
    }

    private static async Task<HttpStatusCode> CallAsync(WebApplication api, string token)
    {
        using var client = new HttpClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await client.GetAsync($"{api.Urls.First()}/secured");
        return response.StatusCode;
    }

    private static string Sign(SecurityKey key)
    {
        var algorithm = key is ECDsaSecurityKey ? SecurityAlgorithms.EcdsaSha256 : SecurityAlgorithms.HmacSha256;
        return new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
            "Mistruna",
            "Mistruna",
            [new Claim("UserId", Guid.NewGuid().ToString())],
            DateTime.UtcNow.AddMinutes(-1),
            DateTime.UtcNow.AddMinutes(5),
            new SigningCredentials(key, algorithm)));
    }

    private static SymmetricSecurityKey Shared(string key) =>
        new(Encoding.UTF8.GetBytes(key)) { KeyId = "mistruna-signing-key" };

    private static ECDsaSecurityKey NewKey() =>
        new(ECDsa.Create(ECCurve.NamedCurves.nistP256))
        {
            KeyId = "issuer",
            CryptoProviderFactory = new CryptoProviderFactory { CacheSignatureProviders = false }
        };
}
