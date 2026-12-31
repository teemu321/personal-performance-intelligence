using System.Net;
using System.Text;
using Cli.Probe;
using Garmin.Api;
using Microsoft.Extensions.Configuration;

namespace Cli.Tests;

/// <summary>Runs the whole probe against invented answers, without network access.</summary>
public sealed class ProbeOutputTests : IDisposable
{
    private const string HandWritten = "maintained by hand";

    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("probe-output-test");

    [Fact]
    public async Task The_probe_writes_only_to_probe_output()
    {
        var docs = _root.CreateSubdirectory("docs");
        var findings = Path.Combine(docs.FullName, "probe-findings.md");
        await File.WriteAllTextAsync(findings, HandWritten);
        var output = _root.CreateSubdirectory("probe-output");
        await File.WriteAllTextAsync(Path.Combine(output.FullName, "garmin-openapi.json"), OpenApi);

        await RunProbeAsync();

        Assert.Equal(HandWritten, await File.ReadAllTextAsync(findings));
        Assert.Equal([findings], Files().Where(file => file.StartsWith(output.FullName + Path.DirectorySeparatorChar) == false));
        var written = Files().Select(file => Path.GetRelativePath(output.FullName, file)).ToList();
        Assert.All(["probe-findings.md", "endpoints.md", "report.md", "report.json"], name => Assert.Contains(name, written));
        // The invented account metadata was collected, so the run was a real one.
        Assert.Contains("(1 activities) | 2031-05-06", await File.ReadAllTextAsync(Path.Combine(output.FullName, "probe-findings.md")));
    }

    [Fact]
    public void The_saved_OpenAPI_document_is_in_probe_output() => Assert.StartsWith("probe-output/", OpenApiSpec.FileName);

    public void Dispose() => _root.Delete(recursive: true);

    private IEnumerable<string> Files() => Directory.EnumerateFiles(_root.FullName, "*", SearchOption.AllDirectories);

    private async Task RunProbeAsync()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Garmin:ApiKey"] = "fake" })
            .Build();
        using var http = new HttpClient(new FakeGarmin()) { BaseAddress = new Uri("https://garmin.example") };
        var tokens = new GarminTokenProvider(http, configuration);
        await new ProbeRunner(new GarminApiClient(http, tokens), tokens, new RequestStats(), new GarminApiOptions(), _root.FullName)
            .RunAsync(CancellationToken.None);
    }

    private const string OpenApi = $$$"""
        {"openapi":"3.0.1","paths":{"{{{Endpoint.ActivitySearch}}}":{"get":{"description":"Invented.","responses":{},"parameters":[
          {"name":"start","in":"query","schema":{"type":"integer"}},
          {"name":"limit","in":"query","schema":{"type":"integer"}}]} } } }
        """;

    private sealed class FakeGarmin : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    request.Method == HttpMethod.Post
                        ? "fake-token"
                        : """[{"activityId":1,"startTimeLocal":"2031-05-06 07:08:09","activityType":{"typeKey":"cycling"}}]""",
                    Encoding.UTF8, "application/json")
            });
    }
}
