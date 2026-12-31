using System.Text.Encodings.Web;
using System.Text.Json;

namespace Cli.Probe;

public sealed record TokenResult(bool Success, bool IsPlainTextJwt, double? RemainingHours);
public sealed record SmokeResult(string Endpoint, int? Status, string? ContentType, int Bytes, int LatencyMs, string Outcome);
public sealed record EndpointShape(string Endpoint, IReadOnlyList<FieldShape> Fields);
public sealed record ActivityHistory(int Total, DateOnly? EarliestStart, IReadOnlyDictionary<string, int> CountsByType, int RunningLast12Months, int Requests);
public sealed record FieldAvailability(string Endpoint, DateOnly From, DateOnly To, int? Status, int Items, IReadOnlyList<FieldShape> Fields);
public sealed record RateObservations(int TotalRequests, double DurationSeconds, IReadOnlyDictionary<int, int> StatusCounts, int NetworkErrors, string? RetryAfter);
public sealed record PassThroughEstimate(string Data, int Requests, double AverageLatencyMs, double EstimatedSeconds, string Basis);

/// <summary>Everything the probe reports. Holds names, types, counts, dates and statuses only; never measured values.</summary>
public sealed class ProbeReport
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public DateTimeOffset StartedAt { get; init; }
    public string? StoppedBecause { get; set; }
    public Dictionary<string, string> FailedSteps { get; } = [];
    public TokenResult? Token { get; set; }
    public int EndpointCount { get; set; }
    public bool SpecIsGetOnly { get; set; }
    public List<SmokeResult> Smoke { get; } = [];
    public List<EndpointShape> Shapes { get; } = [];
    public List<DepthResult> History { get; } = [];
    public ActivityHistory? Activities { get; set; }
    public FitReport? Fit { get; set; }
    public FieldAvailability? Weight { get; set; }
    public FieldAvailability? Vo2Max { get; set; }
    public RateObservations? Rate { get; set; }
    public List<PassThroughEstimate> PassThrough { get; } = [];
}
