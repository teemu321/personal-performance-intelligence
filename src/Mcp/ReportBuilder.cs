using static Mcp.Calculations;

namespace Mcp;

/// <summary>Turns Garmin's responses into tool results. Pure code without I/O.</summary>
public static class ReportBuilder
{
    private const long RunningTypeId = 1;

    public static ActivityList List(IReadOnlyList<GarminActivity> activities, DateTimeOffset fetchedAt) =>
        new(fetchedAt, activities.Count, activities.Select(activity => new ActivityListItem(
            activity.ActivityId,
            FormatLocalTime(activity.StartTimeLocal),
            NameWithoutLocation(activity.ActivityName, activity.LocationName),
            activity.ActivityType?.TypeKey,
            Kilometers(activity.Distance),
            FormatDuration(activity.Duration),
            FormatPace(PaceSecondsPerKm(activity.Distance, activity.Duration)),
            Round(activity.AverageHR, 0),
            Round(activity.ActivityTrainingLoad, 1))).ToList());

    /// <summary>Combines both sources of one activity. The details win, the search item fills the gaps.</summary>
    public static GarminActivity Merge(GarminActivityDetails details, GarminActivity? item)
    {
        var summary = details.SummaryDTO;
        item ??= new GarminActivity();
        return item with
        {
            ActivityId = details.ActivityId ?? item.ActivityId,
            ActivityName = NameWithoutLocation(details.ActivityName ?? item.ActivityName, details.LocationName, item.LocationName),
            LocationName = null,
            ActivityType = details.ActivityTypeDTO ?? item.ActivityType,
            StartTimeLocal = summary?.StartTimeLocal ?? item.StartTimeLocal,
            Distance = summary?.Distance ?? item.Distance,
            Duration = summary?.Duration ?? item.Duration,
            ElevationGain = summary?.ElevationGain ?? item.ElevationGain,
            AverageHR = summary?.AverageHR ?? item.AverageHR,
            MaxHR = summary?.MaxHR ?? item.MaxHR,
            ActivityTrainingLoad = summary?.ActivityTrainingLoad ?? item.ActivityTrainingLoad,
            AerobicTrainingEffect = summary?.TrainingEffect ?? item.AerobicTrainingEffect,
            AnaerobicTrainingEffect = summary?.AnaerobicTrainingEffect ?? item.AnaerobicTrainingEffect,
            TrainingEffectLabel = summary?.TrainingEffectLabel ?? item.TrainingEffectLabel
        };
    }

    public static ActivityReport Activity(
        GarminActivity activity,
        GarminActivitySummary? summary,
        IReadOnlyList<GarminActivity> candidates,
        DateTimeOffset fetchedAt) =>
        new(
            fetchedAt,
            activity.ActivityId,
            FormatLocalTime(activity.StartTimeLocal),
            activity.ActivityName,
            activity.ActivityType?.TypeKey,
            Kilometers(activity.Distance),
            FormatDuration(activity.Duration),
            FormatPace(PaceSecondsPerKm(activity.Distance, activity.Duration)),
            Round(activity.ElevationGain, 0),
            Round(activity.AverageHR, 0),
            Round(activity.MaxHR, 0),
            Zones([activity.HrTimeInZone_1, activity.HrTimeInZone_2, activity.HrTimeInZone_3, activity.HrTimeInZone_4, activity.HrTimeInZone_5]),
            Zones(
                [activity.PowerTimeInZone_1, activity.PowerTimeInZone_2, activity.PowerTimeInZone_3, activity.PowerTimeInZone_4,
                    activity.PowerTimeInZone_5, activity.PowerTimeInZone_6, activity.PowerTimeInZone_7],
                IsRun(activity.ActivityType) ? "Running power is an estimate calculated by the watch, not a measurement." : null),
            Round(activity.ActivityTrainingLoad, 1),
            Round(activity.AerobicTrainingEffect, 1),
            Round(activity.AnaerobicTrainingEffect, 1),
            activity.TrainingEffectLabel,
            activity.VO2MaxValue,
            summary?.DirectWorkoutFeel,
            summary?.DirectWorkoutRpe,
            Compare(activity, candidates));

    public static HeartRateZoneReport HeartRateZones(IReadOnlyList<GarminHeartRateZones> sports, DateTimeOffset fetchedAt) =>
        new(fetchedAt, sports.Select(sport => new SportHeartRateZones(
            sport.Sport,
            sport.TrainingMethod,
            Positive(sport.MaxHeartRateUsed),
            Positive(sport.RestingHeartRateUsed),
            Positive(sport.LactateThresholdHeartRateUsed),
            Limits(sport))).ToList());

    public static bool IsRun(GarminActivityType? type) =>
        type?.TypeKey == "running" || type?.ParentTypeId == RunningTypeId;

    private static int? Positive(int? value) => value > 0 ? value : null;
}
