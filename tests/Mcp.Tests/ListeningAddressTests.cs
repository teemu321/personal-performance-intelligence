using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;

namespace Mcp.Tests;

/// <summary>Starts the real web server: without authentication it must be reachable from this computer only.</summary>
public sealed class ListeningAddressTests
{
    private static readonly string[] Complete =
    [
        "--Auth:TenantId=tenant", "--Auth:ClientId=client", "--Auth:AllowedObjectId=user", "--Auth:Resource=https://ppi.example/mcp"
    ];

    [Theory]
    [InlineData("--environment=Production")]
    [InlineData("--urls=http://0.0.0.0:{port}")]
    [InlineData("--urls=http://0.0.0.0:{port}", "--preferHostingUrls=true")]
    [InlineData("--http_ports={port}", "--preferHostingUrls=true")]
    [InlineData("--Kestrel:Endpoints:Open:Url=http://0.0.0.0:{port}")]
    public async Task Without_authentication_settings_only_loopback_is_opened(params string[] args)
    {
        var otherPort = FreePort().ToString();
        await using var app = McpServer.Build(
            [.. args.Select(arg => arg.Replace("{port}", otherPort)), "--environment=Production"], FreePort(), loadUserSecrets: false);
        await app.StartAsync();

        var addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses;

        Assert.All(addresses, address => Assert.True(new Uri(address).IsLoopback, address));
        Assert.Single(addresses);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Partial_authentication_settings_stop_the_startup(int missing)
    {
        var args = Complete.Where((_, index) => index != missing).ToArray();

        Assert.Throws<InvalidOperationException>(() => McpServer.Build(args, loadUserSecrets: false));
    }

    [Theory]
    [InlineData("http://ppi.example/mcp")]
    [InlineData("https://ppi.example/mcp/")]
    [InlineData("ppi.example/mcp")]
    public void Invalid_resource_stops_the_startup(string resource) =>
        Assert.Throws<InvalidOperationException>(() =>
            McpServer.Build([.. Complete[..3], $"--Auth:Resource={resource}"], loadUserSecrets: false));

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
