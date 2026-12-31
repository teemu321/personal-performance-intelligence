using System.ComponentModel;
using System.Globalization;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace Mcp;

[McpServerToolType]
public sealed class GarminTools(GarminData garmin, ActivityCache cache)
{
    private const string AlwaysCall = " Always call this tool for current data, never answer from memory or earlier conversations. Fields without a value are left out of the response: say that the value is missing, never guess it.";
    private const int MaxLimit = 50;

    [McpServerTool(Name = "list_activities", Title = "List activities", ReadOnly = true)]
    [Description("Lists the user's Garmin activities, newest first: id, local start date and time, name, type, distance, duration (h:mm:ss), pace, average heart rate and Garmin's training load. When count equals the limit, there may be more activities: raise the limit or narrow the dates. Never add up or average these results: use get_training_summary for totals, periods and comparisons between periods." + AlwaysCall)]
    public async Task<ActivityList> ListActivities(
        [Description("First local date to include, yyyy-MM-dd. Default: no lower limit.")] string? from = null,
        [Description("Last local date to include, yyyy-MM-dd. Default: no upper limit.")] string? to = null,
        [Description("Garmin activity type key, for example running, trail_running, treadmill_running, cycling or strength_training. A main type such as running is expected to include its subtypes. Default: all types.")] string? type = null,
        [Description("Maximum number of activities, 1-50.")] int limit = 10,
        CancellationToken ct = default)
    {
        var fromDate = ParseDate(from, "from");
        var toDate = ParseDate(to, "to");
        if (fromDate > toDate)
        {
            throw new McpException("'from' must not be later than 'to'.");
        }
        if (limit is >= 1 and <= MaxLimit)
        {
            return ReportBuilder.List(await garmin.ListAsync(fromDate, toDate, TypeKey(type), limit, ct), DateTimeOffset.Now);
        }
        throw new McpException($"'limit' must be between 1 and {MaxLimit}.");
    }

    [McpServerTool(Name = "get_training_summary", Title = "Training summary", ReadOnly = true)]
    [Description("Returns the training totals of a period, calculated by the server from all activities in it: number of activities, duration (h:mm:ss), distance, Garmin's training load, and minutes and percent in each heart rate zone. The same totals are given per activity type and per week (Monday to Sunday). Use this tool for every question about totals, weeks, months or other periods, and call it once per period to compare periods. Never add up list_activities results yourself. Report the totals as they are, and tell the user about the notes and about weeks with isCompleteWeek false: they are not comparable with full weeks. If allActivitiesIncluded is false, the totals are too small: say so. Activities belong to the day of their local start time. Percentages are shares of the total time in zones." + AlwaysCall)]
    public async Task<TrainingSummary> GetTrainingSummary(
        [Description("First local date to include, yyyy-MM-dd.")] string from,
        [Description("Last local date to include, yyyy-MM-dd.")] string to,
        [Description("Garmin activity type key, for example running, trail_running, treadmill_running, cycling or strength_training. A main type such as running is expected to include its subtypes. Default: all types.")] string? type = null,
        CancellationToken ct = default)
    {
        var fromDate = ParseDate(from, "from") ?? throw new McpException("'from' is required.");
        var toDate = ParseDate(to, "to") ?? throw new McpException("'to' is required.");
        if (fromDate > toDate)
        {
            throw new McpException("'from' must not be later than 'to'.");
        }
        var typeKey = TypeKey(type);
        var (activities, isCut) = await garmin.PeriodAsync(fromDate, toDate, typeKey, ct);
        return TrainingSummaryBuilder.Build(activities, fromDate, toDate, typeKey, isCut, DateTimeOffset.Now);
    }

    [McpServerTool(Name = "get_activity", Title = "Activity details", ReadOnly = true)]
    [Description("Returns one Garmin activity, by default the latest run: distance, duration (h:mm:ss), pace, elevation gain, average and maximum heart rate, minutes and percent in each heart rate and power zone, Garmin's training load and training effect, VO2max, feel and RPE. The average pace includes walking breaks: get_activity_details shows them. serverCalculatedComparison is calculated by this server, not by Garmin: it lists up to 5 earlier activities of the same type and similar distance, their median distance, pace and average heart rate, and the difference to the median (this activity minus the median). The median is used so that one unusual activity does not distort the comparison. Percentages are shares of the total time in zones. Running power is a watch estimate. Feel and RPE are Garmin's raw values whose scale Garmin does not document: do not interpret them as a known scale." + AlwaysCall)]
    public async Task<ActivityReport> GetActivity(
        [Description("Activity id from list_activities. Default: the latest run.")] long? activityId = null,
        CancellationToken ct = default)
    {
        var item = activityId is null
            ? await garmin.LatestRunAsync(ct) ?? throw new McpException("Garmin returned no runs.")
            : null;
        var id = activityId ?? item?.ActivityId ?? throw new McpException("Garmin returned the latest run without an id.");
        var details = await garmin.DetailsAsync(id, ct);
        if (item is null && Calculations.ParseLocalTime(details.SummaryDTO?.StartTimeLocal) is DateTime start)
        {
            item = await garmin.FindAsync(id, DateOnly.FromDateTime(start), ct);
        }
        var activity = ReportBuilder.Merge(details, item);
        var candidates = await garmin.ComparisonCandidatesAsync(activity, ct);
        return ReportBuilder.Activity(activity, details.SummaryDTO, candidates, DateTimeOffset.Now);
    }

    [McpServerTool(Name = "get_activity_details", Title = "Inside one activity", ReadOnly = true)]
    [Description("Shows what happened during one Garmin activity. Use this for questions about pace, heart rate, splits, intervals or walking breaks within one activity. Read results from segments (run, walk and fast parts of a run, detected by this server) and splits (per kilometre). Use totalsByType for totals and for the actual running pace (runningWithoutWalking combines run and fast); do not add up segments yourself. A type that did not occur is left out of totalsByType. total covers the whole activity or the requested range. The curve is only for the overall shape: do not calculate from it. For a closer look at one part, call again with fromSeconds and toSeconds: the curve then gets finer. watchLaps are the laps recorded by the watch, as additional information. All times are timer time from the start, without pauses. missingData tells what the activity does not have." + AlwaysCall + " Always fetch again instead of answering from memory.")]
    public async Task<ActivityDetailsReport> GetActivityDetails(
        [Description("Activity id from list_activities.")] long activityId,
        [Description("Start of the part to look at, in seconds of timer time from the start of the activity. Default: the start.")] int? fromSeconds = null,
        [Description("End of the part to look at, in seconds of timer time from the start of the activity. Default: the end.")] int? toSeconds = null,
        CancellationToken ct = default)
    {
        ActivityDetailsBuilder.CheckRange(fromSeconds, toSeconds);
        var cached = cache.Find(activityId);
        if (cached is null)
        {
            var activity = ReportBuilder.Merge(await garmin.DetailsAsync(activityId, ct), null);
            var file = FitActivityReader.Read(await garmin.OriginalFileAsync(activityId, ct));
            cached = new CachedActivity(cache.Now, activity, file);
            cache.Add(activityId, cached);
        }
        return ActivityDetailsBuilder.Build(cached, fromSeconds, toSeconds);
    }

    [McpServerTool(Name = "get_heart_rate_zones", Title = "Heart rate zones", ReadOnly = true)]
    [Description("Returns the user's current heart rate zone limits in beats per minute for each sport configured in Garmin, and the method they are based on (HR_MAX = percent of maximum heart rate, HR_RESERVE = heart rate reserve, LACTATE_THRESHOLD = lactate threshold heart rate, CUSTOM = set by the user). Sport DEFAULT applies to sports without their own zones." + AlwaysCall)]
    public async Task<HeartRateZoneReport> GetHeartRateZones(CancellationToken ct = default)
    {
        var sports = await garmin.HeartRateZonesAsync(ct);
        return sports.Count > 0
            ? ReportBuilder.HeartRateZones(sports, DateTimeOffset.Now)
            : throw new McpException("Garmin returned no heart rate zones.");
    }

    private static string? TypeKey(string? type) => string.IsNullOrWhiteSpace(type) ? null : type.Trim().ToLowerInvariant();

    private static DateOnly? ParseDate(string? text, string parameter)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }
        return DateOnly.TryParseExact(text.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date
            : throw new McpException($"'{parameter}' must be a date in the format yyyy-MM-dd.");
    }
}
