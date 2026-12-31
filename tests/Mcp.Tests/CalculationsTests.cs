namespace Mcp.Tests;

// All data in these tests is synthetic.
public class CalculationsTests
{
    private static readonly GarminActivityType Running = new("running", 17);

    private static GarminActivity Run(long id, string start, double? distance = 10_000, double? duration = 3000, double? heartRate = 150, GarminActivityType? type = null) =>
        new()
        {
            ActivityId = id,
            StartTimeLocal = start,
            ActivityType = type ?? Running,
            Distance = distance,
            Duration = duration,
            AverageHR = heartRate
        };

    [Theory]
    [InlineData(10_000, 3000, "5:00 min/km")]
    [InlineData(10_000, 2996, "5:00 min/km")] // 299.6 s must not become 4:60
    [InlineData(5_000, 1525, "5:05 min/km")]
    [InlineData(1_000, 725, "12:05 min/km")]
    public void Pace_is_minutes_and_seconds_per_kilometer(double distance, double duration, string expected) =>
        Assert.Equal(expected, Calculations.FormatPace(Calculations.PaceSecondsPerKm(distance, duration)));

    [Theory]
    [InlineData(0d, 3000d)]
    [InlineData(null, 3000d)]
    [InlineData(10_000d, null)]
    [InlineData(10_000d, 0d)]
    public void Pace_is_missing_without_distance_or_duration(double? distance, double? duration) =>
        Assert.Null(Calculations.FormatPace(Calculations.PaceSecondsPerKm(distance, duration)));

    [Theory]
    [InlineData(2473, "0:41:13")]
    [InlineData(3599.7, "1:00:00")]
    [InlineData(90_061, "25:01:01")]
    public void Duration_is_hours_minutes_seconds(double seconds, string expected) =>
        Assert.Equal(expected, Calculations.FormatDuration(seconds));

    [Fact]
    public void Zones_have_minutes_and_percent_of_the_time_in_zones()
    {
        var zones = Calculations.Zones([60, 540, 600, 0, null])!;

        Assert.Equal(20, zones.TotalMinutesInZones);
        Assert.Equal(
            [new ZoneTime(1, 1, 5), new ZoneTime(2, 9, 45), new ZoneTime(3, 10, 50), new ZoneTime(4, 0, 0)],
            zones.Zones);
    }

    [Fact]
    public void Zones_are_missing_when_there_is_no_time_in_them()
    {
        Assert.Null(Calculations.Zones([null, null, null]));
        Assert.Null(Calculations.Zones([0, 0, 0]));
    }

    [Fact]
    public void Comparison_uses_same_type_similar_distance_and_the_last_180_days()
    {
        var current = Run(1, "2030-07-01 08:00:00");
        GarminActivity[] candidates =
        [
            current,
            Run(2, "2030-06-30 08:00:00", distance: 8_000),
            Run(3, "2030-06-29 08:00:00", distance: 12_000),
            Run(4, "2030-06-28 08:00:00", distance: 7_999),
            Run(5, "2030-06-27 08:00:00", distance: 12_001),
            Run(6, "2030-06-26 08:00:00", type: new("trail_running", 1)),
            Run(7, "2030-07-01 09:00:00"), // later than the current one
            Run(8, "2030-01-02 08:00:00"), // 180 days before
            Run(9, "2030-01-01 23:00:00"), // 181 days before
            Run(10, "2030-06-25 08:00:00", distance: null)
        ];

        var comparison = Calculations.Compare(current, candidates)!;

        Assert.Equal([2, 3, 8], comparison.PreviousActivities.Select(activity => activity.ActivityId!.Value));
    }

    [Fact]
    public void Comparison_takes_the_five_latest()
    {
        var candidates = Enumerable.Range(1, 7).Select(day => Run(day, $"2030-06-0{day} 08:00:00"));

        var comparison = Calculations.Compare(Run(100, "2030-07-01T08:00:00.0"), candidates)!;

        Assert.Equal(5, comparison.Count);
        Assert.Equal([7, 6, 5, 4, 3], comparison.PreviousActivities.Select(activity => activity.ActivityId!.Value));
    }

    [Fact]
    public void Comparison_gives_the_difference_to_the_median()
    {
        var current = Run(1, "2030-07-01 08:00:00", distance: 10_000, duration: 2900, heartRate: 152);

        var comparison = Calculations.Compare(current,
        [
            Run(2, "2030-06-20 08:00:00", distance: 9_000, duration: 2700, heartRate: 150),
            Run(3, "2030-06-10 08:00:00", distance: 10_000, duration: 3200, heartRate: 147),
            Run(4, "2030-06-05 08:00:00", distance: 11_000, duration: 3410, heartRate: null)
        ])!;

        Assert.Equal(new ComparisonMedian(10, "5:10 min/km", 148.5), comparison.Median);
        Assert.Equal(new ComparisonDifference(0, -20, "faster than median", 3.5), comparison.DifferenceToMedian);
    }

    [Fact]
    public void Comparison_is_not_distorted_by_one_outlier()
    {
        var current = Run(1, "2030-07-01 08:00:00", duration: 3300, heartRate: 151);

        var comparison = Calculations.Compare(current,
        [
            Run(2, "2030-06-25 08:00:00", duration: 2980, heartRate: 149),
            Run(3, "2030-06-20 08:00:00", duration: 3000, heartRate: 150),
            Run(4, "2030-06-15 08:00:00", duration: 3010, heartRate: 151),
            Run(5, "2030-06-10 08:00:00", duration: 3020, heartRate: 152),
            Run(6, "2030-06-05 08:00:00", duration: 6000, heartRate: 100) // a walk: the average pace would be 6:00 min/km
        ])!;

        Assert.Equal([2, 3, 4, 5, 6], comparison.PreviousActivities.Select(activity => activity.ActivityId!.Value));
        Assert.Equal(new ComparisonMedian(10, "5:01 min/km", 150), comparison.Median);
        Assert.Equal(new ComparisonDifference(0, 29, "slower than median", 1), comparison.DifferenceToMedian);
    }

    [Theory]
    [InlineData(new double[] { 3, 1, 2 }, 2d)]
    [InlineData(new double[] { 4, 1, 3, 2 }, 2.5)]
    [InlineData(new double[] { }, null)]
    public void Median_is_the_middle_value(double[] values, double? expected) =>
        Assert.Equal(expected, Calculations.Median(values.Select(value => (double?)value)));

    [Fact]
    public void Comparison_without_earlier_activities_has_no_median()
    {
        var comparison = Calculations.Compare(Run(1, "2030-07-01 08:00:00"), [])!;

        Assert.Equal(0, comparison.Count);
        Assert.Null(comparison.Median);
        Assert.Null(comparison.DifferenceToMedian);
    }

    [Fact]
    public void Comparison_is_missing_when_the_activity_has_no_distance() =>
        Assert.Null(Calculations.Compare(Run(1, "2030-07-01 08:00:00", distance: 0), []));

    [Theory]
    [InlineData("Springfield Running", "Springfield", "Running")]
    [InlineData("Springfield - Easy run", "springfield", "Easy run")]
    [InlineData("Springfield", "Springfield", null)]
    [InlineData("Easy run", null, "Easy run")]
    public void Name_does_not_contain_the_location(string name, string? location, string? expected) =>
        Assert.Equal(expected, Calculations.NameWithoutLocation(name, location));

    [Fact]
    public void Zone_limits_end_below_the_next_zone_and_the_last_is_open()
    {
        var limits = Calculations.Limits(new GarminHeartRateZones { Zone1Floor = 100, Zone2Floor = 120, Zone3Floor = 140, Zone4Floor = 160, Zone5Floor = 180 });

        Assert.Equal(
            [new ZoneLimits(1, 100, 119), new ZoneLimits(2, 120, 139), new ZoneLimits(3, 140, 159), new ZoneLimits(4, 160, 179), new ZoneLimits(5, 180, null)],
            limits);
    }
}
