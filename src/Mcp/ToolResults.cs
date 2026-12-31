namespace Mcp;

// Null values are left out of the JSON that the tools return.

public sealed record ActivityList(DateTimeOffset FetchedAt, int Count, IReadOnlyList<ActivityListItem> Activities);

public sealed record ActivityListItem(
    long? ActivityId,
    string? StartTimeLocal,
    string? Name,
    string? Type,
    double? DistanceKm,
    string? DurationHms,
    string? Pace,
    double? AverageHeartRateBpm,
    double? GarminTrainingLoad);

public sealed record ActivityReport(
    DateTimeOffset FetchedAt,
    long? ActivityId,
    string? StartTimeLocal,
    string? Name,
    string? Type,
    double? DistanceKm,
    string? DurationHms,
    string? Pace,
    double? ElevationGainMeters,
    double? AverageHeartRateBpm,
    double? MaxHeartRateBpm,
    ZoneDistribution? HeartRateZones,
    ZoneDistribution? PowerZones,
    double? GarminTrainingLoad,
    double? AerobicTrainingEffect,
    double? AnaerobicTrainingEffect,
    string? GarminTrainingEffectLabel,
    double? Vo2MaxMlPerKgPerMin,
    double? FeelGarminRawValue,
    double? RpeGarminRawValue,
    Comparison? ServerCalculatedComparison);

public sealed record ZoneDistribution(string? Source, double TotalMinutesInZones, IReadOnlyList<ZoneTime> Zones);

public sealed record ZoneTime(int Zone, double Minutes, double PercentOfTimeInZones);

/// <summary>Calculated by this server, not by Garmin.</summary>
public sealed record Comparison(
    string Criteria,
    int Count,
    IReadOnlyList<ComparedActivity> PreviousActivities,
    ComparisonMedian? Median,
    ComparisonDifference? DifferenceToMedian);

public sealed record ComparedActivity(
    long? ActivityId,
    string? StartTimeLocal,
    double? DistanceKm,
    string? Pace,
    double? AverageHeartRateBpm);

public sealed record ComparisonMedian(double? DistanceKm, string? Pace, double? AverageHeartRateBpm);

/// <summary>This activity minus the median of the previous ones.</summary>
public sealed record ComparisonDifference(
    double? DistanceKm,
    double? PaceSecondsPerKm,
    string? PaceMeaning,
    double? AverageHeartRateBpm);

public sealed record HeartRateZoneReport(DateTimeOffset FetchedAt, IReadOnlyList<SportHeartRateZones> Sports);

public sealed record SportHeartRateZones(
    string? Sport,
    string? Method,
    int? MaxHeartRateUsedBpm,
    int? RestingHeartRateUsedBpm,
    int? LactateThresholdHeartRateUsedBpm,
    IReadOnlyList<ZoneLimits> Zones);

/// <summary>ToBpm is missing when the zone has no upper limit or the next zone's lower limit is unknown.</summary>
public sealed record ZoneLimits(int Zone, int FromBpm, int? ToBpm);

/// <summary>Calculated by this server from the activities of the period.</summary>
public sealed record TrainingSummary(
    DateTimeOffset FetchedAt,
    DateOnly From,
    DateOnly To,
    string? TypeFilter,
    bool AllActivitiesIncluded,
    IReadOnlyList<string> Notes,
    TrainingTotals Total,
    IReadOnlyList<TypeSummary> ByType,
    IReadOnlyList<WeekSummary> ByWeek);

public sealed record TypeSummary(string? Type, TrainingTotals Totals);

public sealed record WeekSummary(DateOnly Monday, DateOnly Sunday, bool IsCompleteWeek, string? IncompleteReason, TrainingTotals Totals);

/// <summary>A sum covers the activities that have the value. The Without counts are missing when every activity has it.</summary>
public sealed record TrainingTotals(
    int Count,
    string? DurationHms,
    double? DistanceKm,
    double? GarminTrainingLoad,
    int? ActivitiesWithoutTrainingLoad,
    ZoneDistribution? HeartRateZones,
    int? ActivitiesWithoutHeartRateZones);


/// <summary>Calculated by this server from the samples of the original file. Times are timer time.</summary>
public sealed record ActivityDetailsReport(
    DateTimeOffset FetchedAt,
    long? ActivityId,
    string? StartTimeLocal,
    string? Name,
    string? Type,
    RangeTotal Total,
    string? CadenceUnit,
    IReadOnlyList<string>? MissingData,
    IReadOnlyList<string> Notes,
    IReadOnlyList<PauseInfo> Pauses,
    TotalsByType? TotalsByType,
    IReadOnlyList<SegmentInfo>? Segments,
    IReadOnlyList<KilometerSplit>? Splits,
    CurveData? Curve,
    IReadOnlyList<WatchLap>? WatchLaps);

public sealed record RangeTotal(
    bool IsWholeActivity,
    int FromSeconds,
    int ToSeconds,
    string? DurationHms,
    double? DistanceKm,
    string? AveragePace,
    double? AverageHeartRateBpm,
    double? MaxHeartRateBpm,
    double? AverageCadence);

/// <summary>Sums over the segments of each type. A type without segments is missing. RunningWithoutWalking is run and fast together.</summary>
public sealed record TotalsByType(SegmentTotals? Run, SegmentTotals? Walk, SegmentTotals? Fast, SegmentTotals? RunningWithoutWalking);

/// <summary>Average pace is total time divided by total distance. Average heart rate is weighted by time.</summary>
public sealed record SegmentTotals(int Segments, string? DurationHms, double? DistanceKm, string? AveragePace, double? AverageHeartRateBpm);

public sealed record PauseInfo(int StartSeconds, string? StartHms, string? DurationHms);

/// <summary>Type is run, walk or fast. Step length is what Garmin Connect calls stride length.</summary>
public sealed record SegmentInfo(
    string Type,
    int StartSeconds,
    int EndSeconds,
    string? StartHms,
    string? DurationHms,
    double? DistanceKm,
    string? AveragePace,
    string? BestPace,
    double? AverageHeartRateBpm,
    double? MaxHeartRateBpm,
    double? AverageCadence,
    double? AverageStepLengthMeters);

/// <summary>IsPartial is true when the split is shorter than a kilometre, otherwise it is missing.</summary>
public sealed record KilometerSplit(
    int Kilometer,
    bool? IsPartial,
    double? DistanceKm,
    int StartSeconds,
    string? DurationHms,
    string? Pace,
    double? AverageHeartRateBpm,
    double? MaxHeartRateBpm);

/// <summary>Column names once, then one row per step. A missing value in a row is null.</summary>
public sealed record CurveData(int StepSeconds, IReadOnlyList<string> Columns, IReadOnlyList<object?[]> Rows);

/// <summary>The watch's own values.</summary>
public sealed record WatchLap(
    int StartSeconds,
    string? DurationHms,
    double? DistanceKm,
    string? AveragePace,
    double? AverageHeartRateBpm,
    double? MaxHeartRateBpm);
