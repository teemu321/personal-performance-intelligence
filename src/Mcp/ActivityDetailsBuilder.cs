using System.Globalization;
using ModelContextProtocol;
using static Mcp.Calculations;

namespace Mcp;

/// <summary>Builds the get_activity_details result from the samples of one activity. Pure code without I/O.</summary>
public static class ActivityDetailsBuilder
{
    public const int MaxCurvePoints = 200;
    public const double BestPaceWindowSeconds = 10;
    /// <summary>A slower pace means standing still and is left out.</summary>
    private const double SlowestPaceSecondsPerKm = 3600;
    /// <summary>A shorter rest after the last full kilometre is only rounding.</summary>
    private const double MinSplitMeters = 1;
    private const double TimerToleranceSeconds = 5;
    private static readonly int[] CurveSteps = [5, 10, 15, 30, 60, 120];

    public static ActivityDetailsReport Build(CachedActivity cached, int? fromSeconds, int? toSeconds)
    {
        var (activity, file) = (cached.Activity, cached.File);
        var timeline = new Timeline(file.Samples);
        var (from, to) = Range(timeline.Duration, fromSeconds, toSeconds);
        var isWhole = from == 0 && to == timeline.Duration;
        var isRun = file.IsRun || ReportBuilder.IsRun(activity.ActivityType);
        var detection = isRun && (timeline.HasCadence || timeline.HasSpeed) ? SegmentDetector.Detect(timeline) : null;
        var segments = detection?.Segments
            .Where(segment => segment.Start < to && segment.End > from)
            .Select(segment => new DetectedSegment(segment.Kind, Math.Max(segment.Start, from), Math.Min(segment.End, to)))
            .ToList();
        var laps = file.Laps.Where(lap => lap.Start < to && lap.Start + (lap.Duration ?? 0) > from).ToList();

        return new ActivityDetailsReport(
            cached.FetchedAt,
            activity.ActivityId,
            FormatLocalTime(activity.StartTimeLocal),
            activity.ActivityName,
            activity.ActivityType?.TypeKey,
            Total(timeline, from, to, isWhole),
            timeline.HasCadence ? file.CadenceIsSteps ? "steps per minute" : "as recorded by the device" : null,
            Missing(timeline, isRun),
            Notes(timeline, file, detection, isWhole, laps.Count > 0),
            file.Pauses.Where(pause => pause.Start >= from && pause.Start <= to)
                .Select(pause => new PauseInfo(Whole(pause.Start), FormatDuration(pause.Start), FormatDuration(pause.Duration)))
                .ToList(),
            segments is null ? null : ByType(timeline, segments),
            segments?.Select(segment => Segment(timeline, segment.Kind, segment.Start, segment.End)).ToList(),
            timeline.HasDistance ? Splits(timeline, from, to) : null,
            Curve(timeline, from, to),
            laps.Count > 0 ? laps.Select(Lap).ToList() : null);
    }

    /// <summary>The smallest step that keeps the curve within the limit. Very long activities continue in steps of two minutes.</summary>
    public static int CurveStep(double durationSeconds)
    {
        var fitting = CurveSteps.FirstOrDefault(step => Math.Ceiling(durationSeconds / step) <= MaxCurvePoints);
        var longest = CurveSteps[^1];
        return fitting > 0 ? fitting : (int)Math.Ceiling(durationSeconds / MaxCurvePoints / longest) * longest;
    }

    /// <summary>The part of the check that needs no data, so that a wrong call fails before the download.</summary>
    public static void CheckRange(int? fromSeconds, int? toSeconds)
    {
        if (fromSeconds < 0 || toSeconds < 0)
        {
            throw new McpException("'fromSeconds' and 'toSeconds' must not be negative.");
        }
        if ((fromSeconds ?? 0) >= toSeconds)
        {
            throw new McpException("'fromSeconds' must be smaller than 'toSeconds'.");
        }
    }

    private static (double From, double To) Range(double duration, int? fromSeconds, int? toSeconds)
    {
        CheckRange(fromSeconds, toSeconds);
        var last = Math.Ceiling(duration);
        return fromSeconds >= last || toSeconds > last
            ? throw new McpException(string.Create(CultureInfo.InvariantCulture,
                $"The range is outside the activity: its timer time is {last:0} seconds ({FormatDuration(duration)})."))
            : (fromSeconds ?? 0, Math.Min(toSeconds ?? duration, duration));
    }

    private static RangeTotal Total(Timeline timeline, double from, double to, bool isWhole) =>
        new(
            isWhole,
            Whole(from),
            Whole(to),
            FormatDuration(Whole(to) - Whole(from)),
            KilometersBetween(timeline, from, to),
            Pace(timeline, from, to),
            Round(timeline.HeartRate(from, to), 0),
            Round(timeline.MaxHeartRate(from, to), 0),
            Round(timeline.Cadence(from, to), 0));

    private static TotalsByType ByType(Timeline timeline, List<DetectedSegment> segments)
    {
        return new TotalsByType(
            Sum(SegmentKind.Run), Sum(SegmentKind.Walk), Sum(SegmentKind.Fast), Sum(SegmentKind.Run, SegmentKind.Fast));

        SegmentTotals? Sum(params SegmentKind[] kinds)
        {
            var ranges = segments.Where(segment => kinds.Contains(segment.Kind)).Select(segment => (From: segment.Start, To: segment.End)).ToList();
            var seconds = ranges.Sum(range => range.To - range.From);
            var meters = timeline.HasDistance ? ranges.Sum(range => timeline.Distance(range.From, range.To)) : null;
            return ranges.Count > 0
                ? new SegmentTotals(
                    ranges.Count,
                    FormatDuration(seconds),
                    Round(meters / 1000, 3),
                    FormatPace(Moving(PaceSecondsPerKm(meters, seconds))),
                    Round(timeline.HeartRate(ranges), 0))
                : null;
        }
    }

    private static SegmentInfo Segment(Timeline timeline, SegmentKind kind, double from, double to) =>
        new(
            kind.ToString().ToLowerInvariant(),
            Whole(from),
            Whole(to),
            FormatDuration(from),
            FormatDuration(Whole(to) - Whole(from)),
            KilometersBetween(timeline, from, to),
            Pace(timeline, from, to),
            FormatPace(Moving(1000 / BestSpeed(timeline, from, to))),
            Round(timeline.HeartRate(from, to), 0),
            Round(timeline.MaxHeartRate(from, to), 0),
            Round(timeline.Cadence(from, to), 0),
            Round(timeline.StepLength(from, to), 2));

    /// <summary>The fastest window inside the segment, moved one second at a time.</summary>
    private static double? BestSpeed(Timeline timeline, double from, double to)
    {
        var window = Math.Min(BestPaceWindowSeconds, to - from);
        return Enumerable.Range(0, (int)(to - from - window) + 1).Max(i => timeline.Speed(from + i, from + i + window));
    }

    private static List<KilometerSplit> Splits(Timeline timeline, double from, double to)
    {
        var start = timeline.Distance(0, from)!.Value;
        var end = timeline.Distance(0, to)!.Value;
        var splits = new List<KilometerSplit>();
        for (var kilometer = (int)(start / 1000); kilometer * 1000 < end; kilometer++)
        {
            var isStartCut = kilometer * 1000 < start;
            var isEndCut = (kilometer + 1) * 1000 > end;
            var splitFrom = isStartCut ? from : Math.Max(from, timeline.TimeAtDistance(kilometer * 1000));
            var splitTo = isEndCut ? to : timeline.TimeAtDistance((kilometer + 1) * 1000);
            var distance = timeline.Distance(splitFrom, splitTo);
            if (distance >= MinSplitMeters)
            {
                splits.Add(new KilometerSplit(
                    kilometer + 1,
                    isStartCut || isEndCut ? true : null,
                    Round(distance / 1000, 3),
                    Whole(splitFrom),
                    FormatDuration(splitTo - splitFrom),
                    Pace(timeline, splitFrom, splitTo),
                    Round(timeline.HeartRate(splitFrom, splitTo), 0),
                    Round(timeline.MaxHeartRate(splitFrom, splitTo), 0)));
            }
        }
        return splits;
    }

    private static CurveData? Curve(Timeline timeline, double from, double to)
    {
        var step = CurveStep(to - from);
        var columns = new List<(string Name, Func<double, double, object?> Value)> { ("startSeconds", (start, _) => Whole(start)) };
        if (timeline.HasDistance)
        {
            columns.Add(("paceMinPerKm", (start, end) => FormatMinutes(Moving(timeline.Pace(start, end)))));
        }
        if (timeline.HasHeartRate)
        {
            columns.Add(("averageHeartRateBpm", (start, end) => Round(timeline.HeartRate(start, end), 0)));
        }
        if (timeline.HasCadence)
        {
            columns.Add(("cadence", (start, end) => Round(timeline.Cadence(start, end), 0)));
        }
        return columns.Count > 1
            ? new CurveData(
                step,
                columns.Select(column => column.Name).ToList(),
                Enumerable.Range(0, (int)Math.Ceiling((to - from) / step))
                    .Select(i => (Start: from + i * step, End: Math.Min(from + (i + 1) * step, to)))
                    .Select(point => columns.Select(column => column.Value(point.Start, point.End)).ToArray())
                    .ToList())
            : null;
    }

    private static WatchLap Lap(FitLap lap) =>
        new(
            Whole(lap.Start),
            FormatDuration(lap.Duration),
            lap.DistanceMeters > 0 ? Kilometers(lap.DistanceMeters) : null,
            FormatPace(Moving(PaceSecondsPerKm(lap.DistanceMeters, lap.Duration))),
            Round(lap.AverageHeartRate, 0),
            Round(lap.MaxHeartRate, 0));

    private static List<string>? Missing(Timeline timeline, bool isRun)
    {
        var missing = new List<string>();
        if (timeline.HasDistance == false)
        {
            missing.Add(timeline.HasSpeed ? "distance: no average pace or kilometre splits" : "distance: no pace, kilometre splits or fast segments");
        }
        if (timeline.HasHeartRate == false)
        {
            missing.Add("heart rate");
        }
        if (timeline.HasCadence == false)
        {
            missing.Add(isRun ? "cadence: walking is detected from speed only, which is less reliable" : "cadence");
        }
        if (isRun == false)
        {
            missing.Add("segments: only calculated for running activities");
        }
        return missing.Count > 0 ? missing : null;
    }

    private static List<string> Notes(Timeline timeline, FitActivity file, SegmentDetection? detection, bool isWhole, bool hasLaps)
    {
        var notes = new List<string> { "All times are timer time from the start of the activity: pauses are excluded and listed separately. A pace is missing where there was practically no movement." };
        if (detection is not null)
        {
            var typical = detection.TypicalRunSpeed is double speed and > 0
                ? string.Create(CultureInfo.InvariantCulture, $" Fast means clearly faster than the typical running pace of this activity ({FormatPace(1000 / speed)}).")
                : "";
            notes.Add($"Segments are detected by this server, not by the watch, and their boundaries can be off by a few seconds. Walk includes standing still while the timer runs.{typical} Best pace is the fastest {BestPaceWindowSeconds:0} seconds of the segment, or the whole segment if it is shorter, from the speed recorded by the watch. Average pace is time divided by the recorded distance, which can lag by some seconds: in segments under about 30 seconds it is only approximate and can differ from the best pace.");
        }
        if (isWhole == false)
        {
            notes.Add($"Only the requested range is included: segments and kilometres are cut at its edges.{(hasLaps ? " Watch laps that overlap the range are shown whole." : "")}");
        }
        if (Math.Abs(timeline.Duration - (file.WatchTimerSeconds ?? timeline.Duration)) > TimerToleranceSeconds)
        {
            notes.Add($"The watch reports a timer time of {FormatDuration(file.WatchTimerSeconds)}, but the samples cover {FormatDuration(timeline.Duration)}: some pauses or samples may be missing from the file.");
        }
        return notes;
    }

    private static string? Pace(Timeline timeline, double from, double to) => FormatPace(Moving(timeline.Pace(from, to)));

    private static double? Moving(double? pace) => pace <= SlowestPaceSecondsPerKm ? pace : null;

    /// <summary>Difference of rounded totals, so that the parts add up to the whole.</summary>
    private static double? KilometersBetween(Timeline timeline, double from, double to) =>
        Round(Round(timeline.Distance(0, to) / 1000, 3) - Round(timeline.Distance(0, from) / 1000, 3), 3);

    private static int Whole(double seconds) => (int)Math.Round(seconds, MidpointRounding.AwayFromZero);
}
