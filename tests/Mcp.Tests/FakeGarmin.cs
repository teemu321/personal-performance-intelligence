using System.Net;
using System.Text;
using Garmin.Api;
using Microsoft.Extensions.Configuration;

namespace Mcp.Tests;

/// <summary>Answers like Garmin without any network access. All values are invented.</summary>
internal sealed class FakeGarmin(HttpStatusCode status) : HttpMessageHandler
{
    public const string ApiKey = "fake-api-key-51f2";
    public const string AccessToken = "fake-access-token-93ab";
    public const string ActivityName = "Invented run 6120";
    public const string ActivityId = "987654321";

    public static GarminData Data(HttpStatusCode status)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Garmin:ApiKey"] = ApiKey })
            .Build();
        var http = new HttpClient(new FakeGarmin(status)) { BaseAddress = new Uri("https://garmin.example") };
        var tokens = new GarminTokenProvider(http, configuration);
        return new GarminData(new GarminApiClient(http, tokens), tokens);
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        const string activity = $$"""{"activityId":{{ActivityId}},"activityName":"{{ActivityName}}"}""";
        var path = request.RequestUri!.AbsolutePath;
        var response = request.Method == HttpMethod.Post
            ? Answer(HttpStatusCode.OK, AccessToken)
            : Answer(status, path.EndsWith("/activities") ? $"[{activity}]" : activity);
        return Task.FromResult(response);
    }

    private static HttpResponseMessage Answer(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
}
