namespace Garmin.Api;

public sealed class GarminApiOptions
{
    public Uri BaseUrl { get; init; } = new("https://personal.connectapi.garmin.com");
    public double RequestsPerSecond { get; init; } = 1;
    public int MaxAttempts { get; init; } = 4;
    public TimeSpan InitialBackoff { get; init; } = TimeSpan.FromSeconds(2);
    public TimeSpan AttemptTimeout { get; init; } = TimeSpan.FromSeconds(100);
}
