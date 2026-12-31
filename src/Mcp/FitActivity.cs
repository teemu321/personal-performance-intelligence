namespace Mcp;

// What get_activity_details keeps of a FIT file. Times are timer time: seconds from the start without pauses.
// There is deliberately no place for positions.

/// <summary>Speed is metres per second as recorded by the watch. Cadence is steps per minute for activities on foot, otherwise as recorded.</summary>
public sealed record FitSample(double Time, double? DistanceMeters, double? Speed, double? HeartRate, double? Cadence, double? StepLengthMeters);

/// <summary>Start is the timer time at which the timer stopped. Duration is clock time.</summary>
public sealed record FitPause(double Start, double Duration);

/// <summary>A lap with the watch's own values.</summary>
public sealed record FitLap(double Start, double? Duration, double? DistanceMeters, double? AverageHeartRate, double? MaxHeartRate);

/// <summary>WatchTimerSeconds is the watch's own total, used only as a check.</summary>
public sealed record FitActivity(
    IReadOnlyList<FitSample> Samples,
    IReadOnlyList<FitPause> Pauses,
    IReadOnlyList<FitLap> Laps,
    bool IsRun,
    bool CadenceIsSteps,
    double? WatchTimerSeconds);
