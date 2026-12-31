namespace Mcp;

/// <summary>
/// The samples of one activity as running totals over timer time. Every value of a time range is calculated from
/// the full-resolution samples and weighted by time, so irregular sample intervals do not distort it.
/// </summary>
public sealed class Timeline
{
    /// <summary>Heart rate and cadence are unknown between samples that are further apart than this.</summary>
    private const double MaxGapSeconds = 30;

    private readonly double[] _times;
    private readonly double[]? _distance;
    private readonly Totals? _speed;
    private readonly double?[] _heartRates;
    private readonly Totals? _heartRate;
    private readonly Totals? _cadence;
    private readonly Totals? _stepLength;

    public Timeline(IEnumerable<FitSample> samples)
    {
        var merged = Merge(samples);
        _times = [.. merged.Select(sample => sample.Time)];
        _distance = Distances(merged);
        _speed = merged.Any(sample => sample.Speed > 0) ? Totals.Create(_times, [.. merged.Select(sample => sample.Speed)]) : null;
        _heartRates = [.. merged.Select(sample => sample.HeartRate)];
        _heartRate = Totals.Create(_times, _heartRates);
        _cadence = Totals.Create(_times, [.. merged.Select(sample => sample.Cadence)]);
        _stepLength = Totals.Create(_times, [.. merged.Select(sample => sample.StepLengthMeters)]);
    }

    public double Duration => _times[^1];
    public bool HasDistance => _distance is not null;
    public bool HasSpeed => _speed is not null || HasDistance;
    public bool HasHeartRate => _heartRate is not null;
    public bool HasCadence => _cadence is not null;

    public double? Distance(double from, double to) =>
        _distance is null ? null : Interpolate(_times, _distance, to) - Interpolate(_times, _distance, from);

    /// <summary>
    /// Metres per second for finding changes of speed: the watch's own speed, or distance per time when there is none.
    /// The recorded distance stops and jumps for up to ten seconds in poor GPS reception, the recorded speed does not.
    /// </summary>
    public double? Speed(double from, double to) => _speed?.Mean(_times, from, to) ?? Distance(from, to) / (to - from);

    /// <summary>Time divided by distance.</summary>
    public double? Pace(double from, double to) => Calculations.PaceSecondsPerKm(Distance(from, to), to - from);

    public double? HeartRate(double from, double to) => HeartRate([(from, to)]);
    /// <summary>One time-weighted average over several separate ranges.</summary>
    public double? HeartRate(IReadOnlyList<(double From, double To)> ranges) => _heartRate?.Mean(_times, ranges);
    public double? Cadence(double from, double to) => _cadence?.Mean(_times, from, to);
    public double? StepLength(double from, double to) => _stepLength?.Mean(_times, from, to);

    public double? MaxHeartRate(double from, double to)
    {
        double? max = null;
        for (var i = FirstIndexAtOrAfter(_times, from); i < _times.Length && _times[i] <= to; i++)
        {
            max = _heartRates[i] is double value && (max is null || value > max) ? value : max;
        }
        return max;
    }

    /// <summary>The time at which the distance from the start was reached.</summary>
    public double TimeAtDistance(double meters)
    {
        var distance = _distance ?? throw new InvalidOperationException("The activity has no distance.");
        var i = FirstIndexAtOrAfter(distance, meters);
        return i == 0 ? _times[0]
            : i == distance.Length ? Duration
            : _times[i - 1] + (_times[i] - _times[i - 1]) * (meters - distance[i - 1]) / (distance[i] - distance[i - 1]);
    }

    /// <summary>One sample per moment, starting at 0. Two samples can share a timer time around a pause.</summary>
    private static List<FitSample> Merge(IEnumerable<FitSample> samples)
    {
        var merged = new List<FitSample> { new(0, null, null, null, null, null) };
        foreach (var sample in samples.OrderBy(sample => sample.Time))
        {
            var last = merged[^1];
            if (sample.Time > last.Time)
            {
                merged.Add(sample);
            }
            else
            {
                merged[^1] = new FitSample(
                    last.Time,
                    sample.DistanceMeters ?? last.DistanceMeters,
                    sample.Speed ?? last.Speed,
                    sample.HeartRate ?? last.HeartRate,
                    sample.Cadence ?? last.Cadence,
                    sample.StepLengthMeters ?? last.StepLengthMeters);
            }
        }
        return merged;
    }

    /// <summary>Distance from the start at every sample. Gaps are filled evenly, so the total stays right.</summary>
    private static double[]? Distances(List<FitSample> samples)
    {
        if (samples.Any(sample => sample.DistanceMeters > 0))
        {
            // The first sample already has a metre or two: that distance belongs to the first interval.
            var times = new List<double> { 0 };
            var known = new List<double> { 0 };
            foreach (var sample in samples.Skip(1).Where(sample => sample.DistanceMeters.HasValue))
            {
                times.Add(sample.Time);
                known.Add(Math.Max(known[^1], sample.DistanceMeters!.Value));
            }
            double[] knownTimes = [.. times];
            double[] knownDistances = [.. known];
            return [.. samples.Select(sample => Interpolate(knownTimes, knownDistances, sample.Time))];
        }
        return null;
    }

    private static double Interpolate(double[] times, double[] values, double time)
    {
        var i = FirstIndexAtOrAfter(times, time);
        return i == 0 ? values[0]
            : i == times.Length ? values[^1]
            : values[i - 1] + (values[i] - values[i - 1]) * (time - times[i - 1]) / (times[i] - times[i - 1]);
    }

    private static int FirstIndexAtOrAfter(double[] sorted, double value)
    {
        var (low, high) = (0, sorted.Length);
        while (low < high)
        {
            var middle = (low + high) / 2;
            (low, high) = sorted[middle] < value ? (middle + 1, high) : (low, middle);
        }
        return low;
    }

    /// <summary>Value times seconds, and the seconds that have a value, both from the start to each sample.</summary>
    private sealed record Totals(double[] Sums, double[] Seconds)
    {
        public static Totals? Create(double[] times, double?[] values)
        {
            if (values.Any(value => value.HasValue))
            {
                var totals = new Totals(new double[times.Length], new double[times.Length]);
                for (var i = 1; i < times.Length; i++)
                {
                    var seconds = times[i] - times[i - 1];
                    // Halfway between the two samples, or the one that exists.
                    var value = seconds <= MaxGapSeconds ? ((values[i - 1] ?? values[i]) + (values[i] ?? values[i - 1])) / 2 : null;
                    totals.Sums[i] = totals.Sums[i - 1] + (value * seconds ?? 0);
                    totals.Seconds[i] = totals.Seconds[i - 1] + (value.HasValue ? seconds : 0);
                }
                return totals;
            }
            return null;
        }

        public double? Mean(double[] times, double from, double to) => Mean(times, [(from, to)]);

        public double? Mean(double[] times, IReadOnlyList<(double From, double To)> ranges)
        {
            var seconds = ranges.Sum(range => Interpolate(times, Seconds, range.To) - Interpolate(times, Seconds, range.From));
            var sum = ranges.Sum(range => Interpolate(times, Sums, range.To) - Interpolate(times, Sums, range.From));
            return seconds > 1e-6 ? sum / seconds : null;
        }
    }
}
