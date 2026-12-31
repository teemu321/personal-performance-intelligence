using System.Net;
using System.Net.Http.Headers;

namespace Garmin.Api;

public sealed record GarminResponse(int Status, string? ContentType, byte[] Body, TimeSpan Latency)
{
    public bool IsSuccess => Status is >= 200 and < 300;
}

/// <summary>GET-only client for the Garmin Connect Personal API.</summary>
public sealed class GarminApiClient(HttpClient http, GarminTokenProvider tokens)
{
    /// <summary>Creates the HttpClient that the token provider and the API client share, so the throttle is global.</summary>
    public static HttpClient CreateHttpClient(GarminApiOptions options, RequestStats stats) =>
        new(new ThrottleRetryHandler(options, stats, new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All }))
        {
            BaseAddress = options.BaseUrl,
            Timeout = Timeout.InfiniteTimeSpan // The handler applies a timeout per attempt.
        };

    public async Task<GarminResponse> GetAsync(string pathAndQuery, CancellationToken ct)
    {
        var response = await SendAsync(pathAndQuery, await tokens.GetTokenAsync(ct), ct);
        if (response.Status == (int)HttpStatusCode.Unauthorized
            && await tokens.RenewAfterUnauthorizedAsync(ct) is string renewed)
        {
            return await SendAsync(pathAndQuery, renewed, ct);
        }
        return response;
    }

    private async Task<GarminResponse> SendAsync(string pathAndQuery, string token, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, pathAndQuery);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await http.SendAsync(request, ct);
        request.Options.TryGetValue(ThrottleRetryHandler.LatencyKey, out var latency);
        return new GarminResponse(
            (int)response.StatusCode,
            response.Content.Headers.ContentType?.MediaType,
            await response.Content.ReadAsByteArrayAsync(ct),
            latency);
    }
}
