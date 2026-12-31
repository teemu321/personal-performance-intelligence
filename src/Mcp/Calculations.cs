using System.Globalization;

namespace Mcp;

/// <summary>Pure calculations without I/O.</summary>
public static class Calculations
{
    public const int ComparisonDays = 180;
    public const int ComparisonCount = 5;
    public const double ComparisonDistanceTolerance = 0.2;

    public static DateTime? ParseLocalTime(string? text) =>
        DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time) ? time : null;

    public static string? FormatLocalTime(string? text) =>
        ParseLocalTime(text)?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    public static double? PaceSecondsPerKm(double? distanceMeters, double? durationSeconds) =>
        distanceMeters > 0 && durationSeconds > 0 ? durationSeconds / (distanceMeters / 1000) : null;

    public static string? FormatPace(double? secondsPerKm) =>
        FormatMinutes(secondsPerKm) is string minutes ? $"{minutes} min/km" : null;

    /// <summary>m:ss</summary>
    public static string? FormatMinutes(double? durationSeconds)
    {
        if (durationSeconds is double value)
        {
            var seconds = (long)Math.Round(value, MidpointRounding.AwayFromZero);
            return string.Create(CultureInfo.InvariantCulture, $"{seconds / 60}:{seconds % 60:00}");
        }
        return null;
    }

    public static string? FormatDuration(double? durationSeconds)
    {
        if (durationSeconds is double value)
        {
            var seconds = (long)Math.Round(value, MidpointRounding.AwayFromZero);
            return string.Create(CultureInfo.InvariantCulture, $"{seconds / 3600}:{seconds / 60 % 60:00}:{seconds % 60:00}");
        }
        return null;
    }

    public static double? Kilometers(double? meters) => Round(meters / 1000, 2);

    public static double? Round(double? value, int decimals) =>
        value is double number ? Math.Round(number, decimals, MidpointRounding.AwayFromZero) : null;

    /// <summary>Garmin's default activity names start with the place, for example "Springfield Running".</summary>
    public static string? NameWithoutLocation(string? name, params string?[] locations)
    {
        foreach (var location in locations)
        {
            name = string.IsNullOrWhiteSpace(location) ? name : name?.Replace(location.Trim(), "", StringComparison.OrdinalIgnoreCase);
        }
        name = name?.Trim(' ', '-', ',', ':');
        return string.IsNullOrEmpty(name) ? null : name;
    }

    /// <summary>Minutes and percent per zone. The first value is zone 1. Zones without a value are left out.</summary>
    public static ZoneDistribution? Zones(IReadOnlyList<double?> secondsInZone, string? source = null)
    {
        var total = secondsInZone.Sum() ?? 0;
        return total > 0
            ? new ZoneDistribution(source, Math.Round(total / 60, 1), secondsInZone
                .Select((seconds, index) => (Zone: index + 1, Seconds: seconds))
                .Where(zone => zone.Seconds.HasValue)
                .Select(zone => new ZoneTime(
                    zone.Zone,
                    Math.Round(zone.Seconds!.Value / 60, 1),
                    Math.Round(100 * zone.Seconds.Value / total, 1)))
                .ToList())
            : null;
    }

    /// <summary>The middle value, or the mean of the two middle values. Missing values are ignored. Null when there are no values.</summary>
    public static double? Median(IEnumerable<double?> values)
    {
        var sorted = values.OfType<double>().Order().ToList();
        return sorted.Count > 0
            ? (sorted[(sorted.Count - 1) / 2] + sorted[sorted.Count / 2]) / 2
            : null;
    }

    /// <summary>Compares with the latest earlier activities of the same type and similar distance. Null when the activity has no distance, type or start time.</summary>
    public static Comparison? Compare(GarminActivity current, IEnumerable<GarminActivity> candidates)
    {
        if (current.Distance is > 0 && current.ActivityType?.TypeKey is string type && ParseLocalTime(current.StartTimeLocal) is DateTime start)
        {
            var previous = candidates
                .Select(activity => (Activity: activity, Start: ParseLocalTime(activity.StartTimeLocal)))
                .Where(item => item.Start < start && item.Start >= start.Date.AddDays(-ComparisonDays)
                    && item.Activity.ActivityId != current.ActivityId
                    && item.Activity.ActivityType?.TypeKey == type
                    && item.Activity.Distance >= current.Distance * (1 - ComparisonDistanceTolerance)
                    && item.Activity.Distance <= current.Distance * (1 + ComparisonDistanceTolerance))
                .OrderByDescending(item => item.Start)
                .Take(ComparisonCount)
                .Select(item => item.Activity)
                .ToList();
            return BuildComparison(current, type, previous);
        }
        return null;
    }

    private static Comparison BuildComparison(GarminActivity current, string type, List<GarminActivity> previous)
    {
        var criteria = $"Up to {ComparisonCount} latest earlier activities of type {type}, distance within +/-20 %, at most {ComparisonDays} days before this activity. Calculated by this server, not by Garmin. Each median is taken separately over the listed activities that have the value.";
        if (previous.Count > 0)
        {
            var distance = Median(previous.Select(activity => activity.Distance));
            var pace = Median(previous.Select(Pace));
            var heartRate = Median(previous.Select(activity => activity.AverageHR));
            var paceDifference = Round(Pace(current) - pace, 0);
            return new Comparison(
                criteria,
                previous.Count,
                previous.Select(activity => new ComparedActivity(
                    activity.ActivityId,
                    FormatLocalTime(activity.StartTimeLocal),
                    Kilometers(activity.Distance),
                    FormatPace(Pace(activity)),
                    Round(activity.AverageHR, 0))).ToList(),
                new ComparisonMedian(Kilometers(distance), FormatPace(pace), Round(heartRate, 1)),
                new ComparisonDifference(
                    Kilometers(current.Distance - distance),
                    paceDifference,
                    PaceMeaning(paceDifference),
                    Round(current.AverageHR - heartRate, 1)));
        }
        return new Comparison(criteria, 0, [], null, null);
    }

    private static double? Pace(GarminActivity activity) => PaceSecondsPerKm(activity.Distance, activity.Duration);

    private static string? PaceMeaning(double? difference) => difference switch
    {
        < 0 => "faster than median",
        > 0 => "slower than median",
        0 => "same as median",
        _ => null
    };

    /// <summary>Each zone ends one beat below the next zone's lower limit. Zone 5 has no upper limit.</summary>
    public static IReadOnlyList<ZoneLimits> Limits(GarminHeartRateZones zones)
    {
        int?[] floors = [zones.Zone1Floor, zones.Zone2Floor, zones.Zone3Floor, zones.Zone4Floor, zones.Zone5Floor];
        return floors
            .Select((floor, index) => (Zone: index + 1, Floor: floor, Next: floors.ElementAtOrDefault(index + 1)))
            .Where(zone => zone.Floor.HasValue)
            .Select(zone => new ZoneLimits(zone.Zone, zone.Floor!.Value, zone.Next - 1))
            .ToList();
    }
}
