using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Garmin.Api;
using ModelContextProtocol;
using ModelContextProtocol.AspNetCore;

namespace Mcp;

/// <summary>
/// Builds the server in one of two modes. With authentication settings it listens on all addresses and every
/// MCP request needs a valid token. Without them it listens on loopback only.
/// </summary>
public static class McpServer
{
    public const int PublicPort = 8080;

    public static WebApplication Build(string[] args, int localPort = 5100, bool loadUserSecrets = true)
    {
        var builder = WebApplication.CreateBuilder(args);
        var access = AccessSettings.Read(builder.Configuration);

        // The listening address is decided here only. Outside settings (ASPNETCORE_URLS, PreferHostingUrls,
        // Kestrel:Endpoints) are discarded, so they cannot open a public address without authentication.
        builder.WebHost.UseUrls().PreferHostingUrls(false);
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.Configure(new ConfigurationBuilder().Build());
            if (access is null)
            {
                kestrel.ListenLocalhost(localPort);
            }
            else
            {
                kestrel.ListenAnyIP(PublicPort);
            }
        });
        // Foreign Host headers are rejected (DNS rebinding).
        builder.Configuration["AllowedHosts"] = access?.Resource.Host ?? "localhost;127.0.0.1;[::1]";
        if (access is null && loadUserSecrets)
        {
            builder.Configuration.AddUserSecrets(typeof(McpServer).Assembly, optional: true);
        }

        // Tokens, keys and activity data must never reach the logs. The MCP SDK logs tool errors and, on lower
        // levels, whole messages, so it is silenced: tool errors are returned to the client anyway.
        builder.Logging
            .AddFilter((string?)null, LogLevel.Warning)
            .AddFilter("Microsoft.Hosting.Lifetime", LogLevel.Information)
            .AddFilter("ModelContextProtocol", LogLevel.None);

        builder.Services.AddSingleton(services => CreateGarminData(services.GetRequiredService<IConfiguration>()));
        builder.Services.AddSingleton(new ActivityCache(TimeProvider.System));
        var toolJson = new JsonSerializerOptions(McpJsonUtilities.DefaultOptions)
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };
        builder.Services.AddMcpServer()
            .WithHttpTransport(options => options.SessionMode = HttpServerSessionMode.Stateless)
            .WithTools<GarminTools>(toolJson);

        if (access is null)
        {
            var local = builder.Build();
            local.MapMcp("/mcp");
            return local;
        }

        builder.Services.AddEntraAccess(access);
        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapMcp("/mcp").RequireAuthorization(EntraAccess.OwnerPolicy);
        return app;
    }

    private static GarminData CreateGarminData(IConfiguration configuration)
    {
        var defaults = new GarminApiOptions();
        var options = new GarminApiOptions
        {
            BaseUrl = configuration["Garmin:BaseUrl"] is string url ? new Uri(url) : defaults.BaseUrl,
            // Somebody is waiting for the answer: give up sooner than the probe does.
            MaxAttempts = 2,
            AttemptTimeout = TimeSpan.FromSeconds(20)
        };
        var http = GarminApiClient.CreateHttpClient(options, new RequestStats());
        var tokens = new GarminTokenProvider(http, configuration);
        return new GarminData(new GarminApiClient(http, tokens), tokens);
    }
}
