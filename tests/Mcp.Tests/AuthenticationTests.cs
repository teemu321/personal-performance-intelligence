using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace Mcp.Tests;

public sealed class AuthenticationTests(AuthenticationTests.Server server) : IClassFixture<AuthenticationTests.Server>
{
    private const string TenantId = "11111111-1111-1111-1111-111111111111";
    private const string ClientId = "22222222-2222-2222-2222-222222222222";
    private const string UserId = "33333333-3333-3333-3333-333333333333";
    private const string Resource = "https://ppi.example/mcp";
    private const string Issuer = $"https://login.microsoftonline.com/{TenantId}/v2.0";

    private static readonly RsaSecurityKey TrustedKey = NewKey();

    [Fact]
    public async Task Valid_token_can_call_the_tool()
    {
        var response = await CallTool(Token());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains(FakeGarmin.ActivityName, await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, FakeGarmin.ActivityName)]
    [InlineData(HttpStatusCode.Forbidden, "HTTP 403")]
    public async Task Logs_contain_no_token_key_or_activity_data(HttpStatusCode garminStatus, string expectedAnswer)
    {
        await using var ownServer = new Server { GarminStatus = garminStatus };
        var token = Token();
        var rejected = Token(userId: "44444444-4444-4444-4444-444444444444");

        Assert.Contains(expectedAnswer, await (await CallTool(token, ownServer)).Content.ReadAsStringAsync());
        await CallTool(rejected, ownServer);
        await CallTool(Token(key: NewKey()), ownServer);
        ownServer.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Test").LogWarning("capture works");

        var logs = ownServer.Logs.Text;
        Assert.Contains("capture works", logs);
        Assert.All(
            [token, rejected, FakeGarmin.ApiKey, FakeGarmin.AccessToken, FakeGarmin.ActivityName, FakeGarmin.ActivityId],
            secret => Assert.DoesNotContain(secret, logs));
    }

    [Fact]
    public async Task Missing_token_gets_401_that_points_to_the_metadata()
    {
        var response = await CallTool(token: null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Contains(
            "resource_metadata=\"https://ppi.example/.well-known/oauth-protected-resource/mcp\"",
            response.Headers.WwwAuthenticate.ToString());
    }

    [Fact]
    public async Task Wrong_audience_gets_401() => await AssertStatus(HttpStatusCode.Unauthorized, Token(audience: Resource));

    [Fact]
    public async Task Wrong_issuer_gets_401() =>
        await AssertStatus(HttpStatusCode.Unauthorized, Token(issuer: "https://login.microsoftonline.com/other/v2.0"));

    [Fact]
    public async Task Expired_token_gets_401() =>
        await AssertStatus(HttpStatusCode.Unauthorized, Token(expires: DateTime.UtcNow.AddHours(-1)));

    [Fact]
    public async Task Untrusted_signature_gets_401() => await AssertStatus(HttpStatusCode.Unauthorized, Token(key: NewKey()));

    [Fact]
    public async Task Wrong_user_gets_403() =>
        await AssertStatus(HttpStatusCode.Forbidden, Token(userId: "44444444-4444-4444-4444-444444444444"));

    [Fact]
    public async Task Wrong_scope_gets_403() => await AssertStatus(HttpStatusCode.Forbidden, Token(scope: "other.scope"));

    [Fact]
    public async Task Metadata_is_public_and_names_the_resource_server_and_scope()
    {
        var json = await Client().GetStringAsync("/.well-known/oauth-protected-resource/mcp");
        var metadata = JsonDocument.Parse(json).RootElement;

        Assert.Equal(Resource, metadata.GetProperty("resource").GetString());
        Assert.Equal(
            $"https://login.microsoftonline.com/{TenantId}/oauth21/2026-08",
            Assert.Single(metadata.GetProperty("authorization_servers").EnumerateArray()).GetString());
        Assert.Equal(
            $"{Resource}/mcp.access",
            Assert.Single(metadata.GetProperty("scopes_supported").EnumerateArray()).GetString());
    }

    private async Task AssertStatus(HttpStatusCode expected, string token) =>
        Assert.Equal(expected, (await CallTool(token)).StatusCode);

    private HttpClient Client(Server? other = null) =>
        (other ?? server).CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://ppi.example") });

    private async Task<HttpResponseMessage> CallTool(string? token, Server? other = null)
    {
        const string body = """{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"get_activity","arguments":{}}}""";
        using var request = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Accept.ParseAdd("text/event-stream");
        request.Headers.Authorization = token is null ? null : new AuthenticationHeaderValue("Bearer", token);
        return await Client(other).SendAsync(request);
    }

    private static RsaSecurityKey NewKey() => new(RSA.Create(2048)) { KeyId = Guid.NewGuid().ToString() };

    private static string Token(
        string audience = ClientId,
        string issuer = Issuer,
        string userId = UserId,
        string scope = "mcp.access",
        DateTime? expires = null,
        RsaSecurityKey? key = null)
    {
        var expiry = expires ?? DateTime.UtcNow.AddHours(1);
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Audience = audience,
            Issuer = issuer,
            NotBefore = expiry.AddHours(-2),
            IssuedAt = expiry.AddHours(-2),
            Expires = expiry,
            Claims = new Dictionary<string, object> { ["oid"] = userId, ["scp"] = scope },
            SigningCredentials = new SigningCredentials(key ?? TrustedKey, SecurityAlgorithms.RsaSha256),
        });
    }

    public sealed class Server : WebApplicationFactory<Program>
    {
        public HttpStatusCode GarminStatus { get; init; } = HttpStatusCode.OK;
        public LogCapture Logs { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Production"); // Development would load the real user secrets.
            builder.UseSetting("Logging:LogLevel:Default", "Trace"); // The server's own log filters must win.
            builder.UseSetting("Auth:TenantId", TenantId);
            builder.UseSetting("Auth:ClientId", ClientId);
            builder.UseSetting("Auth:AllowedObjectId", UserId);
            builder.UseSetting("Auth:Resource", Resource);

            builder.ConfigureTestServices(services =>
            {
                // Replaces Entra's published signing keys with the local test key; no network access.
                services.Configure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options =>
                {
                    options.Configuration = new OpenIdConnectConfiguration { Issuer = Issuer };
                    options.Configuration.SigningKeys.Add(TrustedKey);
                });
                services.AddSingleton(FakeGarmin.Data(GarminStatus));
                services.AddSingleton<ILoggerProvider>(Logs);
            });
        }
    }
}
