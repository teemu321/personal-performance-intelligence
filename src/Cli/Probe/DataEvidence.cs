using System.Globalization;
using System.Text.Json;

namespace Cli.Probe;

/// <summary>
/// Finds the dates for which a response holds real data. A day without data can still come back as an object
/// with a date, ids and goals, so each endpoint lists the fields that prove a measurement exists.
/// </summary>
public static class DataEvidence
{
    private static readonly Dictionary<string, string[]> Fields = new()
    {
        ["/fitnessage-service/fitnessage/v2/{calendarDate}"] = ["fitnessAge"],
        ["/goal-service/goal/user/effective/weightgoal/{startDate}/{endDate}"] = ["userGoals", "userGoalRanges"],
        ["/hrv-service/hrv/daily/{fromDate}/{toDate}"] = ["lastNightAvg", "weeklyAvg"],
        ["/hrv-service/hrv/{calendarDate}"] = ["lastNightAvg", "hrvReadings"],
        ["/metrics-service/metrics/maxmet/daily/{startDate}/{endDate}"] = ["vo2MaxValue", "vo2MaxPreciseValue"],
        ["/nutrition-service/food/logs/{date}"] = ["loggedFoodsWithServingSizes", "dailyNutritionContent"],
        ["/periodichealth-service/menstrualcycle/dayview/{calendarDate}"] = ["dayLog", "daySummary"],
        ["/periodichealth-service/menstrualcycle/summary/{calendarDate}"] = ["startDate", "currentPhase"],
        ["/sleep-service/sleep/dailySleep"] = ["sleepTimeSeconds"],
        ["/sleep-service/sleep/dailySleepSummariesByDate"] = ["sleepTimeSeconds"],
        ["/usersummary-service/stats/hydration/daily/{startDate}/{endDate}"] = ["valueInML"],
        ["/usersummary-service/stats/steps/daily/{startDate}/{endDate}"] = ["totalSteps"],
        ["/usersummary-service/stats/stress/daily/{startDate}/{endDate}"] = ["values"],
        ["/usersummary-service/usersummary/daily"] = ["includesWellnessData", "includesActivityData", "totalSteps"],
        ["/usersummary-service/v2/dailysummaries"] = ["includesWellnessData", "includesActivityData"],
        ["/weight-service/weight/all/{startDate}/{endDate}"] = ["weight"],
        ["/weight-service/weight/range/{startDate}/{endDate}"] = ["numOfWeightEntries"],
        ["/wellness-service/wellness/bodyBattery/reports/daily"] = ["charged", "drained", "bodyBatteryValuesArray"],
        ["/wellness-service/wellness/daily/spo2acclimation/{calendarDate}"] = ["averageSpO2", "spO2SingleValues"],
        ["/wellness-service/wellness/dailyHeartRate"] = ["maxHeartRate", "restingHeartRate"],
        ["/wellnessactivity-service/activity/summary/range/{fromDate}/{untilDate}"] = ["wellnessActivityType"]
    };

    private static readonly string[] DateFields = ["calendarDate", "summaryDate", "date"];

    /// <summary>Dates with data inside [from, to]. Items without a date of their own count as the last day.</summary>
    public static List<DateOnly> FindDates(string endpointPath, JsonElement root, DateOnly from, DateOnly to)
    {
        var dates = new SortedSet<DateOnly>();
        Visit(root, Fields.GetValueOrDefault(endpointPath), to, dates);
        // A single-day answer belongs to the requested day, whatever dates it mentions.
        return from == to && dates.Count > 0 ? [to] : [.. dates.Where(d => d >= from && d <= to)];
    }

    private static void Visit(JsonElement element, string[]? evidence, DateOnly date, SortedSet<DateOnly> dates)
    {
        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                Visit(item, evidence, date, dates);
            }
        }
        else if (element.ValueKind == JsonValueKind.Object)
        {
            var ownDate = OwnDate(element) ?? date;
            foreach (var property in element.EnumerateObject())
            {
                var isEvidence = evidence?.Contains(property.Name)
                    ?? (DateFields.Contains(property.Name) || property.Name.StartsWith("userProfile", StringComparison.OrdinalIgnoreCase)) == false;
                if (isEvidence && HasContent(property.Value))
                {
                    dates.Add(ownDate);
                }
                else
                {
                    Visit(property.Value, evidence, ownDate, dates);
                }
            }
        }
    }

    private static bool HasContent(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.Number => value.GetDouble() > 0,
        JsonValueKind.String => value.GetString()!.Length > 0,
        JsonValueKind.Array => value.GetArrayLength() > 0,
        JsonValueKind.Object => value.EnumerateObject().Any(p => HasContent(p.Value)),
        _ => false
    };

    private static DateOnly? OwnDate(JsonElement element)
    {
        foreach (var name in DateFields)
        {
            if (element.TryGetProperty(name, out var value))
            {
                var text = value.ValueKind switch
                {
                    JsonValueKind.String => value.GetString(),
                    JsonValueKind.Object when value.TryGetProperty("localDate", out var local) && local.ValueKind == JsonValueKind.String => local.GetString(),
                    _ => null
                };
                if (text?.Length >= 10 && DateOnly.TryParseExact(text[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                {
                    return date;
                }
            }
        }
        return null;
    }
}
