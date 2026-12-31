namespace Mcp.Tests;

// All data in these tests is synthetic. 2031-03-03 and 2031-03-10 are Mondays.
public class TrainingSummaryTests
{
    private static readonly DateTimeOffset LongAfter = new(2031, 6, 1, 12, 0, 0, TimeSpan.Zero);

    private static GarminActivity Activity(string? start, string? type = "running", double? duration = 3600, double? distance = 10_000, double? load = 100, double?[]? zones = null) =>
        new()
        {
            StartTimeLocal = start,
            ActivityType = type is null ? null : new GarminActivityType(type, 17),
            Duration = duration,
            Distance = distance,
            ActivityTrainingLoad = load,
            HrTimeInZone_1 = zones?[0],
            HrTimeInZone_2 = zones?[1],
            HrTimeInZone_3 = zones?[2],
            HrTimeInZone_4 = zones?[3],
            HrTimeInZone_5 = zones?[4]
        };

    private static TrainingSummary Build(GarminActivity[] activities, string from, string to, bool isCut = false, DateTimeOffset? fetchedAt = null) =>
        TrainingSummaryBuilder.Build(activities, DateOnly.Parse(from), DateOnly.Parse(to), null, isCut, fetchedAt ?? LongAfter);

    [Fact]
    public void Totals_are_summed_for_the_period_and_per_type()
    {
        var summary = Build(
            [
                Activity("2031-03-04 08:00:00", duration: 1800.4, distance: 5_004, load: 50.25, zones: [60, 540, 600, 0, 0]),
                Activity("2031-03-05 08:00:00", duration: 5400.4, distance: 15_004, load: 100.25, zones: [0, 600, 0, 600, 0]),
                Activity("2031-03-06 08:00:00", "cycling", 90_000, 40_000, 30, [600, 0, 0, 0, 0])
            ],
            "2031-03-03", "2031-03-09");

        Assert.Equal((3, "27:00:01", 60.01, 180.5), (summary.Total.Count, summary.Total.DurationHms, summary.Total.DistanceKm, summary.Total.GarminTrainingLoad));
        Assert.Equal(50, summary.Total.HeartRateZones!.TotalMinutesInZones);
        Assert.Equal(new ZoneTime(1, 11, 22), summary.Total.HeartRateZones.Zones[0]);
        Assert.Equal(["running", "cycling"], summary.ByType.Select(item => item.Type));
        Assert.Equal((2, "2:00:01", 20.01), (summary.ByType[0].Totals.Count, summary.ByType[0].Totals.DurationHms, summary.ByType[0].Totals.DistanceKm));
        Assert.Equal(new ZoneTime(2, 19, 47.5), summary.ByType[0].Totals.HeartRateZones!.Zones[1]);
        Assert.True(summary.AllActivitiesIncluded);
    }

    [Fact]
    public void A_week_runs_from_monday_to_the_end_of_sunday()
    {
        var summary = Build(
            [Activity("2031-03-10 00:00:00"), Activity("2031-03-09 23:59:59"), Activity("2031-03-03 00:00:00")],
            "2031-03-03", "2031-03-16");

        Assert.Equal([new DateOnly(2031, 3, 3), new DateOnly(2031, 3, 10)], summary.ByWeek.Select(week => week.Monday));
        Assert.Equal([new DateOnly(2031, 3, 9), new DateOnly(2031, 3, 16)], summary.ByWeek.Select(week => week.Sunday));
        Assert.Equal([2, 1], summary.ByWeek.Select(week => week.Totals.Count));
        Assert.All(summary.ByWeek, week => Assert.True(week.IsCompleteWeek));
    }

    [Fact]
    public void Weeks_cut_by_the_period_are_marked_incomplete()
    {
        var summary = Build([Activity("2031-03-05 08:00:00")], "2031-03-04", "2031-03-22");

        Assert.Equal([false, true, false], summary.ByWeek.Select(week => week.IsCompleteWeek));
        Assert.Contains("starts on 2031-03-04", summary.ByWeek[0].IncompleteReason);
        Assert.Null(summary.ByWeek[1].IncompleteReason);
        Assert.Contains("ends on 2031-03-22", summary.ByWeek[2].IncompleteReason);
        Assert.Equal(0, summary.ByWeek[1].Totals.Count);
    }

    [Theory]
    [InlineData("2031-03-09T21:59:00Z", false)] // Sunday 23:59 in Helsinki
    [InlineData("2031-03-09T22:01:00Z", true)] // Monday 00:01 in Helsinki
    public void The_current_week_ends_at_midnight_in_Helsinki(string now, bool isComplete)
    {
        var summary = Build([], "2031-03-03", "2031-03-09", fetchedAt: DateTimeOffset.Parse(now));

        Assert.Equal(isComplete, Assert.Single(summary.ByWeek).IsCompleteWeek);
        Assert.Equal(isComplete == false, summary.Notes.Any(note => note.Contains("not over")));
    }

    [Fact]
    public void Future_weeks_are_left_out()
    {
        var summary = Build([], "2031-03-03", "2031-03-31", fetchedAt: DateTimeOffset.Parse("2031-03-12T10:00:00Z"));

        Assert.Equal(2, summary.ByWeek.Count);
        Assert.False(summary.ByWeek[1].IsCompleteWeek);
    }

    [Fact]
    public void An_empty_period_has_zero_activities_and_no_other_values()
    {
        var summary = Build([], "2031-03-03", "2031-03-09");

        Assert.Equal(new TrainingTotals(0, null, null, null, null, null, null), summary.Total);
        Assert.Empty(summary.ByType);
        Assert.Equal(0, Assert.Single(summary.ByWeek).Totals.Count);
        Assert.Contains(summary.Notes, note => note.Contains("no activities"));
        Assert.True(summary.AllActivitiesIncluded);
    }

    [Fact]
    public void Missing_values_are_ignored_and_counted()
    {
        var total = Build(
            [Activity("2031-03-04 08:00:00", load: 70, zones: [60, null, null, null, null]), Activity("2031-03-05 08:00:00", distance: null, load: null)],
            "2031-03-03", "2031-03-09").Total;

        Assert.Equal((10d, 70d), (total.DistanceKm, total.GarminTrainingLoad));
        Assert.Equal((1, 1), (total.ActivitiesWithoutTrainingLoad, total.ActivitiesWithoutHeartRateZones));
        Assert.Equal([new ZoneTime(1, 1, 100)], total.HeartRateZones!.Zones);
    }

    [Fact]
    public void Zone_warning_is_given_only_when_several_types_have_zones()
    {
        double?[] zones = [60, 60, 60, 60, 60];
        var oneType = Build([Activity("2031-03-04 08:00:00", zones: zones), Activity("2031-03-05 08:00:00", "yoga")], "2031-03-03", "2031-03-09");
        var twoTypes = Build([Activity("2031-03-04 08:00:00", zones: zones), Activity("2031-03-05 08:00:00", "cycling", zones: zones)], "2031-03-03", "2031-03-09");

        Assert.DoesNotContain(oneType.Notes, note => note.Contains("differ between sports"));
        Assert.Contains(twoTypes.Notes, note => note.Contains("differ between sports"));
    }

    [Fact]
    public void A_cut_result_says_so_and_does_not_show_unfetched_weeks()
    {
        var summary = Build([Activity("2031-03-19 08:00:00"), Activity("2031-03-12 08:00:00")], "2031-03-03", "2031-03-23", isCut: true);

        Assert.False(summary.AllActivitiesIncluded);
        Assert.Contains(summary.Notes, note => note.StartsWith("INCOMPLETE RESULT") && note.Contains("2031-03-12"));
        Assert.Equal([new DateOnly(2031, 3, 10), new DateOnly(2031, 3, 17)], summary.ByWeek.Select(week => week.Monday));
        Assert.Equal([false, true], summary.ByWeek.Select(week => week.IsCompleteWeek));
    }

    [Fact]
    public void A_long_period_lists_only_the_latest_weeks_but_sums_everything()
    {
        var summary = Build([Activity("2031-03-05 08:00:00"), Activity("2029-01-03 08:00:00")], "2029-01-01", "2031-03-09");

        Assert.Equal(TrainingSummaryBuilder.MaxWeeks, summary.ByWeek.Count);
        Assert.Equal(new DateOnly(2031, 3, 3), summary.ByWeek[^1].Monday);
        Assert.Equal(2, summary.Total.Count);
        Assert.Contains(summary.Notes, note => note.Contains("latest weeks"));
    }

    [Fact]
    public void An_activity_without_a_start_time_is_in_the_totals_only()
    {
        var summary = Build([Activity(null)], "2031-03-03", "2031-03-09");

        Assert.Equal((1, 0), (summary.Total.Count, summary.ByWeek[0].Totals.Count));
        Assert.Contains(summary.Notes, note => note.Contains("no start time"));
    }
}
