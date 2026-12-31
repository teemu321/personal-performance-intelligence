namespace Mcp;

public enum SegmentKind { Run, Walk, Fast }

public sealed record DetectedSegment(SegmentKind Kind, double Start, double End);

/// <summary>TypicalRunSpeed is metres per second, or null when the activity has no speed.</summary>
public sealed record SegmentDetection(IReadOnlyList<DetectedSegment> Segments, double? TypicalRunSpeed);

/// <summary>
/// Divides a run into running, walking and fast segments that cover the whole timer time. Every limit has an enter
/// and an exit value, so that noise around one value does not switch the state back and forth.
/// </summary>
public static class SegmentDetector
{
    /// <summary>Length of the centred window for speed and cadence. Short enough to keep a 10 second burst visible.</summary>
    public const double SmoothingSeconds = 7;

    // Walking, steps per minute. Cadence decides; the speed limit only stops a sensor dropout from looking like walking.
    public const double WalkEnterCadence = 140;
    public const double WalkExitCadence = 150;
    public const double WalkMaxSpeed = 2.6;

    // Walking when there is no cadence, metres per second.
    public const double WalkEnterSpeedWithoutCadence = 1.8;
    public const double WalkExitSpeedWithoutCadence = 2.1;

    // Fast, compared with the median speed of the running time of the same activity, fast parts excluded.
    public const double FastEnterRatio = 1.20;
    public const double FastExitRatio = 1.10;
    /// <summary>Lets intervals fill up to about two thirds of the running time and still stand out.</summary>
    public const double FirstEstimateQuantile = 0.35;

    // Anything shorter is joined to its neighbours.
    public const double MinWalkSeconds = 10;
    public const double MinRunSeconds = 10;
    public const double MinFastSeconds = 8;

    public static SegmentDetection Detect(Timeline timeline)
    {
        var seconds = (int)Math.Ceiling(timeline.Duration);
        var speeds = new double?[seconds];
        var kinds = new SegmentKind[seconds];
        var isWalking = false;
        for (var i = 0; i < seconds; i++)
        {
            var from = Math.Max(0, i + 0.5 - SmoothingSeconds / 2);
            var to = Math.Min(timeline.Duration, i + 0.5 + SmoothingSeconds / 2);
            speeds[i] = timeline.Speed(from, to);
            isWalking = IsWalking(isWalking, timeline.Cadence(from, to), speeds[i]);
            kinds[i] = isWalking ? SegmentKind.Walk : SegmentKind.Run;
        }
        // Too short walks must be gone before the typical speed is calculated.
        kinds = JoinShort(kinds);

        // Long intervals would raise a plain median: start from a slower estimate and take the median without the fast parts.
        var estimate = MarkFast(speeds, kinds, RunSpeedAt(speeds, kinds, FirstEstimateQuantile));
        var typical = RunSpeedAt(speeds, estimate, 0.5);
        kinds = MarkFast(speeds, kinds, typical);
        return new SegmentDetection(
            Parts(JoinShort(kinds)).Select(part => new DetectedSegment(part.Kind, part.Start, Math.Min(part.End, timeline.Duration))).ToList(),
            typical);
    }

    /// <summary>The speed that the given share of the running time does not exceed.</summary>
    private static double? RunSpeedAt(double?[] speeds, SegmentKind[] kinds, double share)
    {
        var sorted = speeds.Where((_, i) => kinds[i] == SegmentKind.Run).OfType<double>().Order().ToList();
        return sorted.Count > 0 ? sorted[(int)((sorted.Count - 1) * share)] : null;
    }

    private static SegmentKind[] MarkFast(double?[] speeds, SegmentKind[] kinds, double? typical)
    {
        var result = kinds.ToArray();
        var isFast = false;
        for (var i = 0; i < result.Length; i++)
        {
            isFast = kinds[i] == SegmentKind.Run && speeds[i] >= typical * (isFast ? FastExitRatio : FastEnterRatio);
            result[i] = isFast ? SegmentKind.Fast : kinds[i];
        }
        return result;
    }

    private static bool IsWalking(bool wasWalking, double? cadence, double? speed) => (cadence, speed) switch
    {
        ({ } steps, _) => steps < (wasWalking ? WalkExitCadence : WalkEnterCadence) && (speed is null || speed <= WalkMaxSpeed),
        (null, { } metres) => metres < (wasWalking ? WalkExitSpeedWithoutCadence : WalkEnterSpeedWithoutCadence),
        _ => wasWalking
    };

    /// <summary>Joins the shortest too short part to its neighbours until every part is long enough.</summary>
    private static SegmentKind[] JoinShort(SegmentKind[] kinds)
    {
        var result = kinds.ToArray();
        while (Parts(result) is { Count: > 1 } parts
            && parts.Where(part => part.Length < MinSeconds(part.Kind)).OrderBy(part => part.Length).FirstOrDefault() is { } shortest)
        {
            Array.Fill(result, Replacement(parts, shortest), shortest.Start, shortest.Length);
        }
        return result;
    }

    private static SegmentKind Replacement(List<Part> parts, Part part)
    {
        var index = parts.IndexOf(part);
        var previous = parts.ElementAtOrDefault(index - 1);
        var next = parts.ElementAtOrDefault(index + 1);
        // A speed-up that is too short between two different neighbours is still running.
        return previous?.Kind != next?.Kind && part.Kind == SegmentKind.Fast ? SegmentKind.Run
            : (previous?.Length ?? 0) >= (next?.Length ?? 0) ? previous!.Kind
            : next!.Kind;
    }

    private static double MinSeconds(SegmentKind kind) => kind switch
    {
        SegmentKind.Walk => MinWalkSeconds,
        SegmentKind.Fast => MinFastSeconds,
        _ => MinRunSeconds
    };

    private static List<Part> Parts(SegmentKind[] kinds)
    {
        var parts = new List<Part>();
        for (var i = 0; i < kinds.Length; i++)
        {
            if (parts.Count > 0 && parts[^1].Kind == kinds[i])
            {
                parts[^1] = parts[^1] with { End = i + 1 };
            }
            else
            {
                parts.Add(new Part(kinds[i], i, i + 1));
            }
        }
        return parts;
    }

    /// <summary>Whole seconds from the start.</summary>
    private sealed record Part(SegmentKind Kind, int Start, int End)
    {
        public int Length => End - Start;
    }
}
