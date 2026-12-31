namespace Garmin.Api;

/// <summary>HTTP 429 from Garmin. The whole run must stop.</summary>
public sealed class GarminRateLimitException(string? retryAfter)
    : Exception($"Garmin returned HTTP 429 (Retry-After: {retryAfter ?? "not sent"}). The run was stopped; wait before running again.")
{
    public string? RetryAfter { get; } = retryAfter;
}
