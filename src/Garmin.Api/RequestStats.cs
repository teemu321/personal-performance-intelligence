using System.Diagnostics;

namespace Garmin.Api;

/// <summary>Counts every HTTP attempt sent to Garmin, retries and token requests included.</summary>
public sealed class RequestStats
{
    private readonly Lock _gate = new();
    private readonly long _startedAt = Stopwatch.GetTimestamp();

    public int TotalRequests { get; private set; }
    public int NetworkErrors { get; private set; }
    public SortedDictionary<int, int> StatusCounts { get; } = [];
    public string? RetryAfter { get; internal set; }
    public TimeSpan Elapsed => Stopwatch.GetElapsedTime(_startedAt);

    internal void RecordStatus(int status)
    {
        lock (_gate)
        {
            TotalRequests++;
            StatusCounts[status] = StatusCounts.GetValueOrDefault(status) + 1;
        }
    }

    internal void RecordNetworkError()
    {
        lock (_gate)
        {
            TotalRequests++;
            NetworkErrors++;
        }
    }
}
