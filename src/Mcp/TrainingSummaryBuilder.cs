using static Mcp.Calculations;

namespace Mcp;

/// <summary>Sums the activities of a period. Pure code without I/O.</summary>
public static class TrainingSummaryBuilder
{
    /// <summary>A longer list would not fit in a chat. The totals still cover the whole period.</summary>
    public const int MaxWeeks = 53;

    private static readonly TimeZoneInfo Helsinki = TimeZoneInfo.FindSystemTimeZoneById("Europe/Helsinki");

    /// <param name="isCut">True when the oldest activities of the period were not fetched.</param>
    public static TrainingSummary Build(
        IReadOnlyList<GarminActivity> activities, DateOnly from, DateOnly to, string? type, bool isCut, DateTimeOffset fetchedAt)
    {
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(fetchedAt, Helsinki).DateTime);
        var dated = activities
            .Where(activity => StartDate(activity).HasValue)
            .ToLookup(activity => Monday(StartDate(activity)!.Value));
        var oldest = activities.Min(StartDate);
        // When the result is cut, nothing is known about the days before the oldest fetched activity.
        var firstWeek = Monday(isCut && oldest > from ? oldest.Value : from);
        var lastDay = to < today ? to : today;

        var weeks = new List<WeekSummary>();
        for (var monday = Monday(lastDay); monday >= firstWeek && weeks.Count < MaxWeeks; monday = monday.AddDays(-7))
        {
            var reason = IncompleteReason(monday, from, to, today, isCut && monday == firstWeek);
            weeks.Add(new WeekSummary(monday, monday.AddDays(6), reason is null, reason, Total(dated[monday])));
        }
        weeks.Reverse();
        var weeksAreCut = weeks.Count == MaxWeeks && weeks[0].Monday > firstWeek;

        var byType = activities
            .GroupBy(activity => activity.ActivityType?.TypeKey)
            .Select(group => new TypeSummary(group.Key, Total(group)))
            .OrderByDescending(item => item.Totals.Count)
            .ThenBy(item => item.Type, StringComparer.Ordinal)
            .ToList();

        var undated = activities.Count(activity => StartDate(activity) is null);
        string?[] notes =
        [
            isCut ? $"INCOMPLETE RESULT: only the {activities.Count} newest activities were fetched, back to {oldest:yyyy-MM-dd}. Older activities of the period are missing from every total. Ask for shorter periods." : null,
            to >= today ? $"The period is not over: today is {today:yyyy-MM-dd} in Europe/Helsinki." : null,
            activities.Count == 0 ? "Garmin returned no activities for this period." : null,
            byType.Count(item => item.Totals.HeartRateZones is not null) > 1 ? "Heart rate zone limits can differ between sports. The combined zone minutes add up each sport's own zones, so the same zone can mean different heart rates." : null,
            weeksAreCut ? $"byWeek lists only the {MaxWeeks} latest weeks. The totals and byType cover the whole period." : null,
            undated > 0 ? $"{undated} activities have no start time: they are in the totals but in no week." : null
        ];
        return new TrainingSummary(fetchedAt, from, to, type, isCut == false, notes.OfType<string>().ToList(), Total(activities), byType, weeks);
    }

    private static TrainingTotals Total(IEnumerable<GarminActivity> source)
    {
        var activities = source.ToList();
        var withLoad = activities.Count(activity => activity.ActivityTrainingLoad.HasValue);
        var withZones = activities.Count(activity => HeartRateSeconds(activity).Any(seconds => seconds > 0));
        return new TrainingTotals(
            activities.Count,
            FormatDuration(Sum(activities.Select(activity => activity.Duration))),
            Kilometers(Sum(activities.Select(activity => activity.Distance))),
            Round(Sum(activities.Select(activity => activity.ActivityTrainingLoad)), 1),
            withLoad < activities.Count ? activities.Count - withLoad : null,
            Zones(Enumerable.Range(0, 5).Select(zone => Sum(activities.Select(activity => HeartRateSeconds(activity)[zone]))).ToList()),
            withZones < activities.Count ? activities.Count - withZones : null);
    }

    private static double?[] HeartRateSeconds(GarminActivity activity) =>
        [activity.HrTimeInZone_1, activity.HrTimeInZone_2, activity.HrTimeInZone_3, activity.HrTimeInZone_4, activity.HrTimeInZone_5];

    /// <summary>Missing values are ignored. Null when there are no values.</summary>
    private static double? Sum(IEnumerable<double?> values)
    {
        var known = values.OfType<double>().ToList();
        return known.Count > 0 ? known.Sum() : null;
    }

    private static string? IncompleteReason(DateOnly monday, DateOnly from, DateOnly to, DateOnly today, bool isCut)
    {
        var sunday = monday.AddDays(6);
        string?[] reasons =
        [
            isCut ? "older activities were not fetched" : null,
            monday < from ? $"the period starts on {from:yyyy-MM-dd}" : null,
            sunday > to ? $"the period ends on {to:yyyy-MM-dd}" : null,
            sunday >= today ? "the week is not over" : null
        ];
        var known = reasons.OfType<string>().ToList();
        return known.Count > 0 ? string.Join("; ", known) : null;
    }

    private static DateOnly? StartDate(GarminActivity activity) =>
        ParseLocalTime(activity.StartTimeLocal) is DateTime start ? DateOnly.FromDateTime(start) : null;

    private static DateOnly Monday(DateOnly date) => date.AddDays(-(((int)date.DayOfWeek + 6) % 7));
}
