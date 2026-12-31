namespace Mcp;

// Only the fields the tools need. Coordinates, owner details and device data are deliberately not modelled.
// Every field may be null or missing in Garmin's responses.

public sealed record GarminActivityType(string? TypeKey, long? ParentTypeId);

/// <summary>An item of the activity search. Zone times and VO2max exist only here, not in the activity details.</summary>
public sealed record GarminActivity
{
    public long? ActivityId { get; init; }
    public string? ActivityName { get; init; }
    /// <summary>Used only to remove the place from the activity name. Never returned.</summary>
    public string? LocationName { get; init; }
    public string? StartTimeLocal { get; init; }
    public GarminActivityType? ActivityType { get; init; }
    public double? Distance { get; init; }
    public double? Duration { get; init; }
    public double? ElevationGain { get; init; }
    public double? AverageHR { get; init; }
    public double? MaxHR { get; init; }
    public double? ActivityTrainingLoad { get; init; }
    public double? AerobicTrainingEffect { get; init; }
    public double? AnaerobicTrainingEffect { get; init; }
    public string? TrainingEffectLabel { get; init; }
    public double? VO2MaxValue { get; init; }
    public double? HrTimeInZone_1 { get; init; }
    public double? HrTimeInZone_2 { get; init; }
    public double? HrTimeInZone_3 { get; init; }
    public double? HrTimeInZone_4 { get; init; }
    public double? HrTimeInZone_5 { get; init; }
    public double? PowerTimeInZone_1 { get; init; }
    public double? PowerTimeInZone_2 { get; init; }
    public double? PowerTimeInZone_3 { get; init; }
    public double? PowerTimeInZone_4 { get; init; }
    public double? PowerTimeInZone_5 { get; init; }
    public double? PowerTimeInZone_6 { get; init; }
    public double? PowerTimeInZone_7 { get; init; }
}

public sealed record GarminActivityDetails
{
    public long? ActivityId { get; init; }
    public string? ActivityName { get; init; }
    /// <summary>Used only to remove the place from the activity name. Never returned.</summary>
    public string? LocationName { get; init; }
    public GarminActivityType? ActivityTypeDTO { get; init; }
    public GarminActivitySummary? SummaryDTO { get; init; }
}

/// <summary>Feel and RPE exist only here, not in the activity search.</summary>
public sealed record GarminActivitySummary
{
    public string? StartTimeLocal { get; init; }
    public double? Distance { get; init; }
    public double? Duration { get; init; }
    public double? ElevationGain { get; init; }
    public double? AverageHR { get; init; }
    public double? MaxHR { get; init; }
    public double? ActivityTrainingLoad { get; init; }
    public double? TrainingEffect { get; init; }
    public double? AnaerobicTrainingEffect { get; init; }
    public string? TrainingEffectLabel { get; init; }
    public double? DirectWorkoutFeel { get; init; }
    public double? DirectWorkoutRpe { get; init; }
}

public sealed record GarminSimpleActivityType(string? Key, string? Parent);

public sealed record GarminHeartRateZones
{
    public string? Sport { get; init; }
    public string? TrainingMethod { get; init; }
    public int? MaxHeartRateUsed { get; init; }
    public int? RestingHeartRateUsed { get; init; }
    public int? LactateThresholdHeartRateUsed { get; init; }
    public int? Zone1Floor { get; init; }
    public int? Zone2Floor { get; init; }
    public int? Zone3Floor { get; init; }
    public int? Zone4Floor { get; init; }
    public int? Zone5Floor { get; init; }
}
