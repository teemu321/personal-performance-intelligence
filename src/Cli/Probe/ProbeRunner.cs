using System.Globalization;
using System.Text.Json;
using Garmin.Api;

namespace Cli.Probe;

public sealed class ProbeRunner(GarminApiClient api, GarminTokenProvider tokens, RequestStats stats, GarminApiOptions options, string root)
{
    private sealed record Activity(long Id, DateOnly? Start, string Type)
    {
        public bool IsRunning => Type.Contains("run", StringComparison.OrdinalIgnoreCase);
    }

    private const int SearchPageSize = 100;
    private const int MaxSearchPages = 500;
    private const int FitFileCount = 3;

    private readonly string _output = Path.Combine(root, "probe-output");
    private readonly DateOnly _today = DateOnly.FromDateTime(DateTime.Today);
    private readonly Dictionary<string, List<double>> _latencies = [];
    private readonly Dictionary<string, byte[]> _smokeBodies = [];
    private readonly HashSet<string> _rejectedEndpoints = [];
    private readonly ProbeReport _report = new() { StartedAt = DateTimeOffset.UtcNow };
    private List<Activity> _activities = [];
    private OpenApiSpec? _spec;

    public async Task<int> RunAsync(CancellationToken ct)
    {
        Directory.CreateDirectory(Path.Combine(_output, "raw", "fit"));
        try
        {
            await StepAsync("1. Token", () => TokenAsync(ct));
            await StepAsync("2-3. OpenAPI document and endpoint inventory", () => InventoryAsync(ct));
            if (_report.Token?.Success == true && _spec is not null)
            {
                await StepAsync("4. Smoke test", () => SmokeAsync(_spec, ct));
                await StepAsync("5. Shape analysis", ShapesAsync);
                await StepAsync("6. History depth: activities", () => ActivityHistoryAsync(Find(Endpoint.ActivitySearch), ct));
                await StepAsync("6. History depth: date-based endpoints", () => HistoryAsync(_spec, ct));
                await StepAsync("7. FIT files", () => FitAsync(Find(Endpoint.ActivityDownload), ct));
                await StepAsync("8. Weight", async () => _report.Weight = await AvailabilityAsync(Find(Endpoint.WeightAll), ct));
                await StepAsync("9. VO2max", async () => _report.Vo2Max = await AvailabilityAsync(Find(Endpoint.Vo2Max), ct));
                await StepAsync("11. Pass-through estimate", EstimateAsync);
            }
        }
        catch (GarminRateLimitException ex)
        {
            _report.StoppedBecause = ex.Message;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            _report.StoppedBecause = "Cancelled by the user.";
        }

        _report.Rate = new RateObservations(stats.TotalRequests, stats.Elapsed.TotalSeconds, stats.StatusCounts, stats.NetworkErrors, stats.RetryAfter);
        await WriteOutputsAsync();
        Console.WriteLine(_report.StoppedBecause is null ? "Done." : $"STOPPED: {_report.StoppedBecause}");
        Console.WriteLine($"{stats.TotalRequests} requests in {stats.Elapsed.TotalMinutes:F1} min. See report.md and probe-findings.md in probe-output/.");
        return _report.StoppedBecause is null && _report.FailedSteps.Count == 0 ? 0 : 1;
    }

    /// <summary>A failed step is reported and the next one still runs; 429 and cancellation stop the run.</summary>
    private async Task StepAsync(string name, Func<Task> step)
    {
        Console.WriteLine($"== {name}");
        try
        {
            await step();
        }
        catch (Exception ex) when (ex is not (GarminRateLimitException or OperationCanceledException))
        {
            RecordFailure(name, ex);
        }
    }

    private void RecordFailure(string name, Exception ex)
    {
        _report.FailedSteps[name] = ErrorText.Types(ex);
        Console.WriteLine($"   FAILED:{Environment.NewLine}{ErrorText.Describe(ex, tokens.Redact)}");
    }

    private async Task TokenAsync(CancellationToken ct)
    {
        _report.Token = new TokenResult(false, false, null);
        await tokens.GetTokenAsync(ct);
        var info = tokens.Info!;
        _report.Token = new TokenResult(true, info.IsPlainTextJwt, (info.ExpiresAt - info.ObtainedAt)?.TotalHours);
        Console.WriteLine($"   Token obtained, remaining lifetime {_report.Token.RemainingHours?.ToString("F1", CultureInfo.InvariantCulture) ?? "unknown"} h");
    }

    private async Task InventoryAsync(CancellationToken ct)
    {
        _spec = await OpenApiSpec.LoadAsync(root, ct);
        _report.EndpointCount = _spec.Endpoints.Count;
        _report.SpecIsGetOnly = _spec.IsGetOnly;
        await File.WriteAllTextAsync(Path.Combine(_output, "endpoints.md"), _spec.ToMarkdown(), ct);
    }

    private async Task SmokeAsync(OpenApiSpec spec, CancellationToken ct)
    {
        // The activity search goes first because other endpoints need an activity id from it.
        foreach (var endpoint in spec.Endpoints.OrderByDescending(e => e.Path == Endpoint.ActivitySearch))
        {
            Console.WriteLine($"   {endpoint.Path}");
            var activityId = (_activities.FirstOrDefault(a => a.IsRunning) ?? _activities.FirstOrDefault())?.Id;
            // Single-day endpoints get yesterday, which is complete; ranges cover the last 7 days.
            var (from, to) = endpoint.IsRange ? (_today.AddDays(-6), _today) : (_today.AddDays(-1), _today.AddDays(-1));
            var request = endpoint.Path == Endpoint.ActivitySearch
                ? endpoint.BuildRequest(from, to, null, ("start", "0"), ("limit", "20"))
                : endpoint.BuildRequest(from, to, activityId);
            if (request is null)
            {
                _report.Smoke.Add(new SmokeResult(endpoint.Path, null, null, 0, 0, "skipped: no value for a required parameter"));
                continue;
            }
            try
            {
                var response = await CallAsync(endpoint, request, ct);
                var extension = response.ContentType?.Contains("json") == true ? "json" : "bin";
                await File.WriteAllBytesAsync(Path.Combine(_output, "raw", $"{endpoint.FileName}.{extension}"), response.Body, ct);
                _report.Smoke.Add(new SmokeResult(endpoint.Path, response.Status, response.ContentType, response.Body.Length,
                    (int)response.Latency.TotalMilliseconds, Outcome(endpoint, response, from, to)));
                if (response.IsSuccess)
                {
                    _smokeBodies[endpoint.Path] = response.Body;
                }
                else if (response.Status != 404)
                {
                    _rejectedEndpoints.Add(endpoint.Path);
                }
                if (endpoint.Path == Endpoint.ActivitySearch && response.IsSuccess)
                {
                    _activities = ParseActivities(response.Body);
                }
            }
            catch (HttpRequestException ex)
            {
                RecordFailure($"4. Smoke test: {endpoint.Path}", ex);
                _report.Smoke.Add(new SmokeResult(endpoint.Path, null, null, 0, 0, "network error"));
                _rejectedEndpoints.Add(endpoint.Path);
            }
        }
    }

    private static string Outcome(Endpoint endpoint, GarminResponse response, DateOnly from, DateOnly to)
    {
        if (response.Status is 204 or 404)
        {
            return "no data";
        }
        if (response.IsSuccess)
        {
            using var json = TryParse(response.Body);
            return json is null || endpoint.IsDateBased == false ? "ok"
                : DataEvidence.FindDates(endpoint.Path, json.RootElement, from, to).Count > 0 ? "ok"
                : "ok, but no data in the response";
        }
        return "error";
    }

    private Task ShapesAsync()
    {
        foreach (var (path, body) in _smokeBodies)
        {
            using var json = TryParse(body);
            if (json is not null)
            {
                _report.Shapes.Add(new EndpointShape(path, ShapeAnalyzer.Analyze(json.RootElement)));
            }
        }
        return Task.CompletedTask;
    }

    private async Task ActivityHistoryAsync(Endpoint endpoint, CancellationToken ct)
    {
        var all = new Dictionary<long, Activity>();
        var requests = 0;
        for (var isMoreExpected = true; isMoreExpected && requests < MaxSearchPages; requests++)
        {
            var request = endpoint.BuildRequest(_today, _today, null,
                ("start", all.Count.ToString(CultureInfo.InvariantCulture)), ("limit", SearchPageSize.ToString(CultureInfo.InvariantCulture)))!;
            var response = await CallAsync(endpoint, request, ct);
            if (response.IsSuccess)
            {
                var before = all.Count;
                foreach (var activity in ParseActivities(response.Body))
                {
                    all[activity.Id] = activity;
                }
                isMoreExpected = all.Count > before;
            }
            else
            {
                throw new InvalidOperationException($"Activity search failed with HTTP {response.Status} after {all.Count} activities.");
            }
        }
        _activities = [.. all.Values.OrderByDescending(a => a.Start)];
        _report.Activities = new ActivityHistory(
            _activities.Count,
            _activities.Min(a => a.Start),
            _activities.GroupBy(a => a.Type).ToDictionary(g => g.Key, g => g.Count()),
            _activities.Count(a => a.IsRunning && a.Start >= _today.AddYears(-1)),
            requests);
        Console.WriteLine($"   {_activities.Count} activities");
    }

    private async Task HistoryAsync(OpenApiSpec spec, CancellationToken ct)
    {
        foreach (var endpoint in spec.Endpoints.Where(e => e.IsDateBased && _rejectedEndpoints.Contains(e.Path) == false))
        {
            Console.WriteLine($"   {endpoint.Path}");
            try
            {
                _report.History.Add(await HistoryDepth.MeasureAsync(endpoint.Path, endpoint.WindowDays, _today,
                    (from, to) => AskWindowAsync(endpoint, from, to, ct)));
            }
            catch (HttpRequestException ex)
            {
                RecordFailure($"6. History depth: {endpoint.Path}", ex);
            }
        }
    }

    private async Task<WindowResult> AskWindowAsync(Endpoint endpoint, DateOnly from, DateOnly to, CancellationToken ct)
    {
        // One missing night would look like missing history, so single-day endpoints get up to three days within a week.
        (DateOnly From, DateOnly To)[] windows = endpoint.IsRange
            ? [(from, to)]
            : [(to, to), (to.AddDays(-3), to.AddDays(-3)), (to.AddDays(-6), to.AddDays(-6))];
        // Fitness age scans the full history by default, which would hide when the data starts.
        (string, string)[] extra = endpoint.Path == Endpoint.FitnessAge ? [("fullHistoryScan", "false")] : [];
        var statuses = new List<int>();
        foreach (var window in windows)
        {
            var response = await CallAsync(endpoint, endpoint.BuildRequest(window.From, window.To, null, extra)!, ct);
            statuses.Add(response.Status);
            using var json = response.IsSuccess ? TryParse(response.Body) : null;
            var dates = json is null ? [] : DataEvidence.FindDates(endpoint.Path, json.RootElement, window.From, window.To);
            if (dates.Count > 0)
            {
                return new WindowResult(dates, statuses);
            }
        }
        return new WindowResult([], statuses);
    }

    private async Task FitAsync(Endpoint endpoint, CancellationToken ct)
    {
        var analyzer = new FitAnalyzer();
        var number = 0;
        foreach (var activity in _activities.Where(a => a.IsRunning).Take(FitFileCount))
        {
            var response = await CallAsync(endpoint, endpoint.BuildRequest(_today, _today, activity.Id)!, ct);
            number++;
            Console.WriteLine($"   file {number}: HTTP {response.Status}");
            if (response.IsSuccess)
            {
                var extension = FitDownload.Container(response.Body) switch { "ZIP" => "zip", "FIT" => "fit", _ => "bin" };
                await File.WriteAllBytesAsync(Path.Combine(_output, "raw", "fit", $"run-{number}.{extension}"), response.Body, ct);
                analyzer.Add(response.Body);
            }
        }
        _report.Fit = analyzer.BuildReport();
        await File.WriteAllTextAsync(Path.Combine(_output, "fit-values.local.md"), ReportWriter.ToMarkdown(analyzer.BuildRanges()), ct);
    }

    private async Task<FieldAvailability> AvailabilityAsync(Endpoint endpoint, CancellationToken ct)
    {
        var from = _today.AddDays(1 - endpoint.WindowDays);
        var response = await CallAsync(endpoint, endpoint.BuildRequest(from, _today, null)!, ct);
        using var json = response.IsSuccess ? TryParse(response.Body) : null;
        return new FieldAvailability(endpoint.Path, from, _today, response.Status,
            json?.RootElement.ValueKind == JsonValueKind.Array ? json.RootElement.GetArrayLength() : 0,
            json is null ? [] : ShapeAnalyzer.Analyze(json.RootElement));
    }

    private Task EstimateAsync()
    {
        foreach (var (name, path) in new[] { ("HRV", Endpoint.HrvDaily), ("Sleep", Endpoint.SleepDaily) })
        {
            var days = Find(path).WindowDays;
            AddEstimate(name, (int)Math.Ceiling(365.0 / days), path, $"daily summaries, {days} days per request");
        }
        if (_report.Activities is { } activities)
        {
            AddEstimate("Running FIT files", activities.RunningLast12Months, Endpoint.ActivityDownload, "one request per run; the activity search comes on top");
        }
        return Task.CompletedTask;
    }

    /// <summary>Requests run one at a time, so each costs the throttle interval or its own latency, whichever is longer.</summary>
    private void AddEstimate(string name, int requests, string path, string basis)
    {
        var latencies = _latencies.GetValueOrDefault(path) ?? [];
        if (latencies.Count > 0)
        {
            var intervalMs = 1000 / options.RequestsPerSecond;
            _report.PassThrough.Add(new PassThroughEstimate(name, requests, latencies.Average(),
                requests * latencies.Average(l => Math.Max(l, intervalMs)) / 1000, $"{basis}; latency from {latencies.Count} calls"));
        }
    }

    private async Task<GarminResponse> CallAsync(Endpoint endpoint, string request, CancellationToken ct)
    {
        var response = await api.GetAsync(request, ct);
        if (response.IsSuccess)
        {
            if (_latencies.TryGetValue(endpoint.Path, out var list) == false)
            {
                _latencies[endpoint.Path] = list = [];
            }
            list.Add(response.Latency.TotalMilliseconds);
        }
        return response;
    }

    private Endpoint Find(string path) =>
        _spec!.Endpoints.FirstOrDefault(e => e.Path == path)
        ?? throw new InvalidOperationException($"{path} is not in the OpenAPI document.");

    private static List<Activity> ParseActivities(byte[] body)
    {
        using var json = TryParse(body);
        return json?.RootElement.ValueKind == JsonValueKind.Array
            ? [.. json.RootElement.EnumerateArray()
                .Where(a => a.TryGetProperty("activityId", out var id) && id.ValueKind == JsonValueKind.Number)
                .Select(a => new Activity(a.GetProperty("activityId").GetInt64(), StartDate(a), TypeKey(a)))]
            : [];
    }

    private static DateOnly? StartDate(JsonElement activity) =>
        activity.TryGetProperty("startTimeLocal", out var start) && start.ValueKind == JsonValueKind.String
        && DateTime.TryParse(start.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)
            ? DateOnly.FromDateTime(time)
            : null;

    private static string TypeKey(JsonElement activity) =>
        activity.TryGetProperty("activityType", out var type) && type.ValueKind == JsonValueKind.Object
        && type.TryGetProperty("typeKey", out var key) && key.ValueKind == JsonValueKind.String
            ? key.GetString()!
            : "unknown";

    private static JsonDocument? TryParse(byte[] body)
    {
        try
        {
            return body.Length > 0 ? JsonDocument.Parse(body) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private async Task WriteOutputsAsync()
    {
        await File.WriteAllTextAsync(Path.Combine(_output, "report.json"), JsonSerializer.Serialize(_report, ProbeReport.JsonOptions));
        await File.WriteAllTextAsync(Path.Combine(_output, "report.md"), ReportWriter.ToMarkdown(_report));
        if (_report.Token?.Success == true)
        {
            // A run without a token learns nothing and must not overwrite earlier findings.
            await File.WriteAllTextAsync(Path.Combine(_output, "probe-findings.md"), Findings.ToMarkdown(_report, _spec?.Endpoints ?? []));
        }
    }
}
