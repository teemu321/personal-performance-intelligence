using System.Globalization;
using System.Text.Json;
using Garmin.Api;
using ModelContextProtocol;

namespace Mcp;

/// <summary>Typed Garmin calls. Every failure becomes an McpException with a message that is safe to show.</summary>
public sealed class GarminData(GarminApiClient client, GarminTokenProvider tokens)
{
    /// <summary>parentTypeId of a parent type, according to the OpenAPI document.</summary>
    private const long ParentTypeMarker = 17;
    private const int MaxSearchResults = 99;
    /// <summary>15 pages at one request per second: about as long as a chat client can wait.</summary>
    public const int MaxPeriodActivities = 15 * MaxSearchResults;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private IReadOnlyList<GarminSimpleActivityType>? _activityTypes;

    public async Task<IReadOnlyList<GarminActivity>> ListAsync(DateOnly? from, DateOnly? to, string? type, int limit, CancellationToken ct) =>
        await SearchAsync(limit, ct,
            ("startDate", Format(from)),
            ("endDate", Format(to)),
            type is null ? ("activityType", null) : (await TypeParameterAsync(type, ct), type));

    /// <summary>All activities of the period, newest first. IsCut tells that there were more than MaxPeriodActivities.</summary>
    public async Task<(IReadOnlyList<GarminActivity> Activities, bool IsCut)> PeriodAsync(DateOnly from, DateOnly to, string? type, CancellationToken ct)
    {
        var typeParameter = type is null ? "activityType" : await TypeParameterAsync(type, ct);
        var activities = new List<GarminActivity>();
        var knownIds = new HashSet<long>();
        for (var start = 0; ; start += MaxSearchResults)
        {
            var page = await SearchAsync(MaxSearchResults, ct,
                ("start", start.ToString(CultureInfo.InvariantCulture)),
                ("startDate", Format(from)),
                ("endDate", Format(to)),
                (typeParameter, type));
            if (start >= MaxPeriodActivities)
            {
                return (activities, page.Count > 0);
            }
            // An activity that is added during the paging moves the others, so one can appear on two pages.
            activities.AddRange(page.Where(activity => activity.ActivityId is null || knownIds.Add(activity.ActivityId.Value)));
            if (page.Count < MaxSearchResults)
            {
                return (activities, false);
            }
        }
    }

    public async Task<GarminActivity?> LatestRunAsync(CancellationToken ct) =>
        (await SearchAsync(1, ct, ("activityType", "running"))).FirstOrDefault();

    /// <summary>Finds the search item of a known activity, because zone times and VO2max exist only there.</summary>
    public async Task<GarminActivity?> FindAsync(long activityId, DateOnly date, CancellationToken ct) =>
        (await SearchAsync(MaxSearchResults, ct,
            ("startDate", Format(date)),
            ("endDate", Format(date)),
            ("excludeChildren", "false")))
        .FirstOrDefault(activity => activity.ActivityId == activityId);

    public async Task<GarminActivityDetails> DetailsAsync(long activityId, CancellationToken ct) =>
        await GetAsync<GarminActivityDetails>($"/activity-service/activity/{activityId}", ct)
        ?? throw new McpException($"Garmin returned no data for activity {activityId}.");

    /// <summary>The original file of the activity, usually a zip that contains one FIT file. Kept in memory only.</summary>
    public async Task<byte[]> OriginalFileAsync(long activityId, CancellationToken ct)
    {
        var file = await FetchAsync($"/download-service/files/activity/{activityId}", ct);
        return file.Length > 0 ? file : throw new McpException($"Garmin has no original file for activity {activityId}.");
    }

    /// <summary>A superset of the activities to compare with. Calculations.Compare makes the exact selection.</summary>
    public async Task<IReadOnlyList<GarminActivity>> ComparisonCandidatesAsync(GarminActivity current, CancellationToken ct)
    {
        if (current.Distance is double distance and > 0
            && current.ActivityType?.TypeKey is string type
            && Calculations.ParseLocalTime(current.StartTimeLocal) is DateTime start)
        {
            var date = DateOnly.FromDateTime(start);
            return await SearchAsync(MaxSearchResults, ct,
                ("startDate", Format(date.AddDays(-Calculations.ComparisonDays))),
                ("endDate", Format(date)),
                ("minDistance", Format(Math.Floor(distance * (1 - Calculations.ComparisonDistanceTolerance)))),
                ("maxDistance", Format(Math.Ceiling(distance * (1 + Calculations.ComparisonDistanceTolerance)))),
                (current.ActivityType.ParentTypeId == ParentTypeMarker ? "activityType" : "activitySubType", type));
        }
        return [];
    }

    public async Task<IReadOnlyList<GarminHeartRateZones>> HeartRateZonesAsync(CancellationToken ct) =>
        await GetAsync<List<GarminHeartRateZones>>("/biometric-service/heartRateZones/v2", ct) ?? [];

    /// <summary>Garmin has separate query parameters for parent types and subtypes.</summary>
    private async Task<string> TypeParameterAsync(string type, CancellationToken ct)
    {
        _activityTypes ??= await GetAsync<List<GarminSimpleActivityType>>("/activity-service/activity/activityTypes/simple", ct);
        var match = _activityTypes?.FirstOrDefault(known => known.Key == type)
            ?? throw new McpException($"Unknown activity type '{type}'. Use a Garmin type key such as running, trail_running, treadmill_running, cycling or strength_training.");
        return match.Parent is null ? "activityType" : "activitySubType";
    }

    private async Task<IReadOnlyList<GarminActivity>> SearchAsync(int limit, CancellationToken ct, params (string Name, string? Value)[] filters)
    {
        var query = string.Concat(filters
            .Where(filter => filter.Value is not null)
            .Select(filter => $"&{filter.Name}={Uri.EscapeDataString(filter.Value!)}"));
        return await GetAsync<List<GarminActivity>>($"/activitylist-service/activities/search/activities?limit={limit}{query}", ct) ?? [];
    }

    /// <summary>Returns null when Garmin has no data (HTTP 204 or an empty body).</summary>
    private async Task<T?> GetAsync<T>(string pathAndQuery, CancellationToken ct) where T : class
    {
        var body = await FetchAsync(pathAndQuery, ct);
        try
        {
            return body.Length > 0 ? JsonSerializer.Deserialize<T>(body, Json) : null;
        }
        catch (JsonException)
        {
            throw new McpException("Garmin's response had an unexpected format.");
        }
    }

    private async Task<byte[]> FetchAsync(string pathAndQuery, CancellationToken ct)
    {
        try
        {
            var response = await client.GetAsync(pathAndQuery, ct);
            return response.IsSuccess ? response.Body : throw new McpException(StatusMessage(response.Status));
        }
        catch (GarminRateLimitException ex)
        {
            throw new McpException(tokens.Redact($"Garmin's rate limit was reached (HTTP 429, Retry-After: {ex.RetryAfter ?? "not sent"}). Wait before trying again."));
        }
        catch (HttpRequestException ex)
        {
            throw new McpException(tokens.Redact($"Garmin could not be reached (network error or timeout). Cause: {ex.GetBaseException().Message}"));
        }
        catch (InvalidOperationException ex)
        {
            // The token provider's own messages: missing key or failed token exchange.
            throw new McpException(tokens.Redact(ex.Message));
        }
    }

    private static string StatusMessage(int status) => status switch
    {
        401 or 403 => $"Garmin refused the request (HTTP {status}). Check that the API key is valid.",
        404 => "Garmin did not find the requested data (HTTP 404).",
        >= 500 => $"Garmin's service failed (HTTP {status}). Try again later.",
        _ => $"Garmin rejected the request (HTTP {status})."
    };

    private static string? Format(DateOnly? date) => date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string Format(double value) => value.ToString("0", CultureInfo.InvariantCulture);
}
