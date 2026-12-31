using ModelContextProtocol;

namespace Mcp.Tests;

/// <summary>All activities are invented.</summary>
public class ActivityDetailsTests
{
    private const double RunSpeed = 2.5; // 6:40 min/km
    private static readonly DateTimeOffset FetchedAt = new(2031, 5, 6, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_steady_run_is_one_segment()
    {
        var report = Report(new Activity().Add(1200, RunSpeed, 168, 145));

        var segment = Assert.Single(report.Segments!);
        Assert.Equal(("run", 0, 1200, 3.0, "6:40 min/km"), (segment.Type, segment.StartSeconds, segment.EndSeconds, segment.DistanceKm, segment.AveragePace));
        Assert.Equal((145, 145, 168), (segment.AverageHeartRateBpm, segment.MaxHeartRateBpm, segment.AverageCadence));
        Assert.Equal("6:40 min/km", segment.BestPace);
        Assert.Null(report.MissingData);
        Assert.Empty(report.Pauses);
    }

    [Fact]
    public void A_walking_break_is_found()
    {
        var report = Report(new Activity().Add(600, RunSpeed, 168).Add(120, 1.6, 118).Add(600, RunSpeed, 168));

        AssertSegments(report, ("run", 0), ("walk", 600), ("run", 720));
        Assert.Equal("6:40 min/km", report.Segments![0].AveragePace);
    }

    [Fact]
    public void Standing_still_has_no_pace_and_belongs_to_walking()
    {
        var report = Report(new Activity().Add(600, RunSpeed, 168).Add(60, 0, 0).Add(600, RunSpeed, 168), 610, 650);

        var segment = Assert.Single(report.Segments!);
        Assert.Equal("walk", segment.Type);
        Assert.Null(segment.AveragePace);
        Assert.Equal(0, segment.DistanceKm);
    }

    [Theory]
    [InlineData(10)]
    [InlineData(12)]
    [InlineData(15)]
    public void Short_fast_bursts_are_found(int seconds)
    {
        var report = Report(new Activity()
            .Add(600, RunSpeed, 168).Add(seconds, 4, 176).Add(60, RunSpeed, 168).Add(seconds, 4, 176).Add(300, RunSpeed, 168));

        AssertSegments(report, ("run", 0), ("fast", 600), ("run", 600 + seconds), ("fast", 660 + seconds), ("run", 660 + 2 * seconds));
        Assert.All(report.Segments!.Where(segment => segment.Type == "fast"),
            segment => Assert.InRange(PaceSeconds(segment.BestPace), 249, 270)); // 4 m/s is 4:10 min/km
    }

    [Theory]
    [InlineData(2.2)]
    [InlineData(3.2)]
    public void Fast_is_relative_to_the_runs_own_pace(double speed)
    {
        var report = Report(new Activity().Add(900, speed, 168).Add(60, speed * 1.4, 176).Add(900, speed, 168));

        AssertSegments(report, ("run", 0), ("fast", 900), ("run", 960));
    }

    [Fact]
    public void Long_intervals_do_not_hide_themselves()
    {
        var activity = new Activity().Add(600, RunSpeed, 168);
        for (var i = 0; i < 4; i++)
        {
            activity.Add(240, 3.4, 174).Add(60, RunSpeed, 168);
        }

        var report = Report(activity);

        Assert.Equal(4, report.Segments!.Count(segment => segment.Type == "fast"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Noisy_speed_does_not_create_small_segments(bool hasRecordedSpeed)
    {
        var report = Report(new Activity(noise: hasRecordedSpeed ? 0.6 : 0.4, hasSpeed: hasRecordedSpeed)
            .Add(600, RunSpeed, 168).Add(120, 1.6, 118).Add(600, RunSpeed, 168));

        AssertSegments(report, ("run", 0), ("walk", 600), ("run", 720));
    }

    [Fact]
    public void Distance_that_freezes_and_jumps_is_not_a_fast_segment()
    {
        var samples = new Activity().Add(900, RunSpeed, 168).Samples
            .Select(sample => sample.Time is > 400 and < 412 ? sample with { DistanceMeters = 1000 } : sample);

        Assert.Single(Build(samples).Segments!);
    }

    [Fact]
    public void A_cadence_dropout_at_running_speed_is_not_walking()
    {
        var report = Report(new Activity().Add(300, 2.9, 168).Add(20, 2.9, 0).Add(300, 2.9, 168));

        Assert.Equal("run", Assert.Single(report.Segments!).Type);
    }

    [Fact]
    public void Segments_cover_the_whole_time_and_distance_without_overlaps()
    {
        var report = Report(new Activity(noise: 0.7)
            .Add(431, 2.63, 167).Add(47, 1.57, 121).Add(13, 4.1, 177).Add(222, 2.41, 165).Add(4, 1.5, 120).Add(95, 2.7, 169));

        Assert.Equal(0, report.Segments![0].StartSeconds);
        Assert.Equal(812, report.Segments[^1].EndSeconds);
        Assert.All(report.Segments.Zip(report.Segments.Skip(1)), pair => Assert.Equal(pair.First.EndSeconds, pair.Second.StartSeconds));
        Assert.Equal(report.Total.DistanceKm!.Value, report.Segments.Sum(segment => segment.DistanceKm!.Value), 6);
    }

    [Fact]
    public void Totals_by_type_are_time_and_distance_sums()
    {
        // Cadence and speed change at the same moment, so the detected boundaries are exact to about a second.
        var totals = Report(new Activity()
            .Add(600, RunSpeed, 168, 140).Add(120, 1.5, 118, 120).Add(60, 4, 176, 170).Add(300, RunSpeed, 168, 150).Add(60, 1.5, 118, 120)).TotalsByType!;

        Assert.Equal((2, 2, 1, 3), (totals.Run!.Segments, totals.Walk!.Segments, totals.Fast!.Segments, totals.RunningWithoutWalking!.Segments));
        Assert.InRange(totals.Walk.DistanceKm!.Value, 0.262, 0.278); // 180 s at 1.5 m/s
        Assert.InRange(totals.RunningWithoutWalking.DistanceKm!.Value, 2.482, 2.498); // 900 s at 2.5 and 60 s at 4 m/s
        Assert.InRange(PaceSeconds(totals.RunningWithoutWalking.AveragePace), 384, 388); // 960 s / 2.49 km
        Assert.InRange(PaceSeconds(totals.Walk.AveragePace), 655, 670);
        // Weighted by time: 143 for run, although the mean of the two segments would be 145.
        Assert.InRange(totals.Run.AverageHeartRateBpm!.Value, 143, 144);
        Assert.InRange(totals.RunningWithoutWalking.AverageHeartRateBpm!.Value, 144, 146);
        Assert.Equal(1140, new[] { totals.RunningWithoutWalking, totals.Walk }.Sum(total => TimeSpan.Parse(total.DurationHms!).TotalSeconds));
    }

    [Fact]
    public void Totals_by_type_are_not_sums_of_rounded_segments()
    {
        var activity = new Activity();
        for (var i = 0; i < 20; i++)
        {
            activity.Add(61, 2.507, 168).Add(31, 1.503, 118);
        }

        var report = Report(activity);
        var totals = report.TotalsByType!;

        Assert.Equal(20 * (61 * 2.507 + 31 * 1.503) / 1000, totals.RunningWithoutWalking!.DistanceKm!.Value + totals.Walk!.DistanceKm!.Value, 0.0011);
        Assert.Equal(20, totals.Walk.Segments);
        Assert.Null(totals.Fast);
        Assert.Equal(totals.Run, totals.RunningWithoutWalking);
    }

    [Fact]
    public void Totals_by_type_respect_the_range()
    {
        var totals = Report(new Activity().Add(600, RunSpeed, 168).Add(120, 1.5, 118).Add(600, RunSpeed, 168), 500, 660).TotalsByType!;

        Assert.Equal((1, 1), (totals.Run!.Segments, totals.Walk!.Segments));
        Assert.InRange(TimeSpan.Parse(totals.Run.DurationHms!).TotalSeconds, 96, 104);
        Assert.InRange(totals.Run.DistanceKm!.Value, 0.24, 0.26);
        Assert.Equal(160, (TimeSpan.Parse(totals.Run.DurationHms!) + TimeSpan.Parse(totals.Walk.DurationHms!)).TotalSeconds);
    }

    [Fact]
    public void Irregular_sample_intervals_are_weighted_by_time()
    {
        // 100 s at 120 bpm in 1 s samples, then 100 s at 160 bpm in 10 s samples: a mean of samples would be about 124.
        var samples = Enumerable.Range(0, 101).Select(i => Sample(i, i * RunSpeed, 120))
            .Concat(Enumerable.Range(1, 10).Select(i => Sample(100 + i * 10, (100 + i * 10) * RunSpeed, 160)));

        var report = Build(samples);

        Assert.InRange(report.Total.AverageHeartRateBpm!.Value, 139, 140);
        Assert.Equal("6:40 min/km", report.Total.AveragePace);
        Assert.Equal("run", Assert.Single(report.Segments!).Type);
    }

    [Fact]
    public void Heart_rate_is_unknown_in_a_long_gap()
    {
        var report = Build([Sample(0, 0, 100), Sample(100, 250, 100), Sample(400, 1000, 200), Sample(420, 1050, 200)]);

        Assert.Equal(200, report.Total.AverageHeartRateBpm);
    }

    [Fact]
    public void Average_pace_is_time_divided_by_distance()
    {
        var report = Report(new Activity().Add(500, 2, 168).Add(500, 4, 168));

        Assert.Equal("5:33 min/km", report.Total.AveragePace); // The mean of the paces would be 6:15.
    }

    [Fact]
    public void Splits_are_exact_and_the_last_partial_kilometre_is_marked()
    {
        var report = Report(new Activity().Add(400, 2.5, 168, 140).Add(320, 3.125, 168, 160).Add(100, 2.5, 168, 150));

        Assert.Equal(
            [(1, null, 1.0, "0:06:40", "6:40 min/km"), (2, null, 1.0, "0:05:20", "5:20 min/km"), (3, true, 0.25, "0:01:40", "6:40 min/km")],
            report.Splits!.Select(split => (split.Kilometer, split.IsPartial, split.DistanceKm!.Value, split.DurationHms!, split.Pace!)));
        Assert.Equal(140, report.Splits![0].AverageHeartRateBpm);
        Assert.Equal(160, report.Splits[1].MaxHeartRateBpm);
    }

    [Fact]
    public void Full_kilometres_have_no_partial_split()
    {
        Assert.All(Report(new Activity().Add(800, RunSpeed, 168)).Splits!, split => Assert.Null(split.IsPartial));
    }

    [Fact]
    public void Missing_distance_is_reported_and_never_zero()
    {
        var report = Report(new Activity(hasDistance: false, hasSpeed: false).Add(300, 0, 168).Add(60, 0, 118).Add(300, 0, 168));

        AssertSegments(report, ("run", 0), ("walk", 300), ("run", 360));
        Assert.All(report.Segments!, segment => Assert.True(segment is { DistanceKm: null, AveragePace: null, BestPace: null }));
        Assert.True(report.TotalsByType!.RunningWithoutWalking is { DurationHms: not null, DistanceKm: null, AveragePace: null });
        Assert.Null(report.Splits);
        Assert.Null(report.Total.DistanceKm);
        Assert.Equal(["startSeconds", "averageHeartRateBpm", "cadence"], report.Curve!.Columns);
        Assert.Contains(report.MissingData!, text => text.StartsWith("distance"));
    }

    [Fact]
    public void Missing_cadence_is_reported_and_walking_is_found_from_speed()
    {
        var report = Report(new Activity(hasCadence: false).Add(600, RunSpeed, 0).Add(120, 1.4, 0).Add(600, RunSpeed, 0));

        AssertSegments(report, ("run", 0), ("walk", 600), ("run", 720));
        Assert.All(report.Segments!, segment => Assert.Null(segment.AverageCadence));
        Assert.Null(report.CadenceUnit);
        Assert.DoesNotContain("cadence", report.Curve!.Columns);
        Assert.Contains(report.MissingData!, text => text.StartsWith("cadence"));
    }

    [Fact]
    public void Other_activities_have_no_segments()
    {
        var report = Build(new Activity().Add(600, 8, 85).Samples, isRun: false);

        Assert.Null(report.Segments);
        Assert.Null(report.TotalsByType);
        Assert.NotEmpty(report.Splits!);
        Assert.Contains(report.MissingData!, text => text.StartsWith("segments"));
    }

    [Theory]
    [InlineData(1, 5)]
    [InlineData(1000, 5)]
    [InlineData(1001, 10)]
    [InlineData(2000, 10)]
    [InlineData(2001, 15)]
    [InlineData(3001, 30)]
    [InlineData(6001, 60)]
    [InlineData(12001, 120)]
    [InlineData(24000, 120)]
    [InlineData(24001, 240)]
    public void The_smallest_step_that_fits_is_used(double duration, int expected) =>
        Assert.Equal(expected, ActivityDetailsBuilder.CurveStep(duration));

    [Theory]
    [InlineData(1000, 200)]
    [InlineData(1003, 101)]
    [InlineData(30000, 125)]
    public void The_curve_has_at_most_200_points(int duration, int expected)
    {
        var curve = Report(new Activity().Add(duration, RunSpeed, 168)).Curve!;

        Assert.Equal(expected, curve.Rows.Count);
        Assert.InRange(curve.Rows.Count, 1, ActivityDetailsBuilder.MaxCurvePoints);
        Assert.All(curve.Rows, row => Assert.Equal(curve.Columns.Count, row.Length));
        Assert.Equal("6:40", curve.Rows[^1][1]);
    }

    [Fact]
    public void Zoom_returns_only_the_range_with_a_finer_curve()
    {
        var activity = new Activity().Add(1500, RunSpeed, 168, 140).Add(120, 1.6, 118, 120).Add(1500, RunSpeed, 168, 140);
        var whole = Report(activity);

        var report = Report(activity, 1400, 1700);

        AssertSegments(report, ("run", 1400), ("walk", 1500), ("run", 1620));
        Assert.Equal(1700, report.Segments![^1].EndSeconds);
        Assert.Equal((false, 1400, 1700, "0:05:00"), (report.Total.IsWholeActivity, report.Total.FromSeconds, report.Total.ToSeconds, report.Total.DurationHms));
        Assert.Equal((30, 5), (whole.Curve!.StepSeconds, report.Curve!.StepSeconds));
        Assert.Equal((1400, 1695), (report.Curve.Rows[0][0], report.Curve.Rows[^1][0]));
        Assert.All(report.Splits!, split => Assert.True(split.IsPartial));
        Assert.Equal([4, 5], report.Splits!.Select(split => split.Kilometer));
    }

    [Fact]
    public void Zoom_keeps_the_typical_pace_of_the_whole_run()
    {
        var activity = new Activity().Add(1500, RunSpeed, 168).Add(120, 3.6, 176).Add(600, RunSpeed, 168);

        Assert.Equal("fast", Assert.Single(Report(activity, 1520, 1600).Segments!).Type);
    }

    [Theory]
    [InlineData(-1, null, "negative")]
    [InlineData(200, 100, "smaller")]
    [InlineData(100, 100, "smaller")]
    [InlineData(null, 0, "smaller")]
    [InlineData(600, null, "600 seconds (0:10:00)")]
    [InlineData(0, 601, "600 seconds (0:10:00)")]
    public void An_invalid_range_gets_a_clear_error(int? from, int? to, string expected)
    {
        var error = Assert.Throws<McpException>(() => Report(new Activity().Add(600, RunSpeed, 168), from, to));

        Assert.Contains(expected, error.Message);
    }

    [Fact]
    public void The_cache_keeps_five_activities_for_fifteen_minutes()
    {
        var clock = new ManualTime();
        var cache = new ActivityCache(clock);
        for (var id = 1; id <= 6; id++)
        {
            cache.Add(id, new CachedActivity(cache.Now, new GarminActivity(), new FitActivity([], [], [], true, true, null)));
            clock.Advance(TimeSpan.FromMinutes(1));
        }

        Assert.Null(cache.Find(1));
        Assert.All(Enumerable.Range(2, 5), id => Assert.NotNull(cache.Find(id)));
        clock.Advance(TimeSpan.FromMinutes(10)); // Activity 2 is now 15 minutes old.
        Assert.Null(cache.Find(2));
        Assert.NotNull(cache.Find(3));
    }

    private static void AssertSegments(ActivityDetailsReport report, params (string Type, int Start)[] expected)
    {
        Assert.Equal(expected.Select(segment => segment.Type), report.Segments!.Select(segment => segment.Type));
        Assert.All(report.Segments!.Zip(expected), pair => Assert.InRange(pair.First.StartSeconds, pair.Second.Start - 4, pair.Second.Start + 4));
    }

    private static int PaceSeconds(string? pace)
    {
        var parts = pace!.Split(' ')[0].Split(':');
        return int.Parse(parts[0]) * 60 + int.Parse(parts[1]);
    }

    private static ActivityDetailsReport Report(Activity activity, int? from = null, int? to = null) =>
        Build(activity.Samples, from, to);

    private static ActivityDetailsReport Build(IEnumerable<FitSample> samples, int? from = null, int? to = null, bool isRun = true) =>
        ActivityDetailsBuilder.Build(
            new CachedActivity(FetchedAt, new GarminActivity { ActivityId = 1 }, new FitActivity([.. samples], [], [], isRun, isRun, null)), from, to);

    private static FitSample Sample(double time, double distance, double heartRate) => new(time, distance, RunSpeed, heartRate, 168, null);

    /// <summary>One sample per second. Noise is a repeatable random error in the speed, in metres per second.</summary>
    private sealed class Activity(double noise = 0, bool hasDistance = true, bool hasSpeed = true, bool hasCadence = true)
    {
        private readonly Random _random = new(7);
        private double _distance;

        public List<FitSample> Samples { get; } = [];

        public Activity Add(int seconds, double speed, double cadence, double heartRate = 140)
        {
            for (var i = Samples.Count == 0 ? 0 : 1; i <= seconds; i++)
            {
                var measured = Math.Max(0, speed + noise * (2 * _random.NextDouble() - 1));
                _distance += Samples.Count == 0 ? 0 : measured;
                Samples.Add(new FitSample(Samples.Count, hasDistance ? _distance : null, hasSpeed ? measured : null, heartRate, hasCadence ? cadence : null, null));
            }
            return this;
        }
    }

    private sealed class ManualTime : TimeProvider
    {
        private DateTimeOffset _now = FetchedAt;

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan time) => _now += time;
    }
}
