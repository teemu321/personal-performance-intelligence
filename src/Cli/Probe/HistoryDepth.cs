namespace Cli.Probe;

/// <summary>Outcome of asking one window: the dates that hold data and the HTTP statuses seen.</summary>
public sealed record WindowResult(IReadOnlyList<DateOnly> Dates, IReadOnlyList<int> Statuses);

public sealed record OffsetCheck(string Offset, DateOnly WindowEnd, bool HasData, IReadOnlyList<int> Statuses);

public sealed record DepthResult(string Endpoint, int WindowDays, IReadOnlyList<OffsetCheck> Checks, DateOnly? EarliestData, DateOnly? LatestEmpty, string Note);

public static class HistoryDepth
{
    private const int ToleranceDays = 7;
    private const int MaxBisectSteps = 20;
    private const int SearchLimitYears = 20;

    private static readonly (string Name, Func<DateOnly, DateOnly> Apply)[] Offsets =
    [
        ("30d", d => d.AddDays(-30)), ("90d", d => d.AddDays(-90)), ("180d", d => d.AddDays(-180)),
        ("1y", d => d.AddYears(-1)), ("2y", d => d.AddYears(-2)), ("3y", d => d.AddYears(-3)),
        ("5y", d => d.AddYears(-5)), ("8y", d => d.AddYears(-8)), ("10y", d => d.AddYears(-10))
    ];

    /// <param name="askWindow">Fetches [from, to] and tells which dates hold data.</param>
    public static async Task<DepthResult> MeasureAsync(string endpoint, int windowDays, DateOnly today, Func<DateOnly, DateOnly, Task<WindowResult>> askWindow)
    {
        var checks = new List<OffsetCheck>();
        DateOnly? earliest = null;
        var empty = today.AddYears(-SearchLimitYears);
        foreach (var (name, apply) in Offsets)
        {
            var end = apply(today);
            var result = await askWindow(end.AddDays(1 - windowDays), end);
            checks.Add(new OffsetCheck(name, end, result.Dates.Count > 0, result.Statuses));
            if (result.Dates.Count > 0)
            {
                earliest = result.Dates.Min();
                empty = today.AddYears(-SearchLimitYears);
            }
            else if (empty == today.AddYears(-SearchLimitYears))
            {
                empty = end;
            }
        }

        if (earliest is null)
        {
            // Nothing 30 days back or earlier: the most recent month is the only place left to look.
            var recent = await askWindow(today.AddDays(1 - windowDays), today);
            earliest = recent.Dates.Count > 0 ? recent.Dates.Min() : null;
        }
        if (earliest is DateOnly found)
        {
            for (var step = 0; step < MaxBisectSteps && found.DayNumber - empty.DayNumber > ToleranceDays; step++)
            {
                var gap = found.DayNumber - empty.DayNumber;
                var end = gap - 1 <= windowDays ? found.AddDays(-1) : empty.AddDays(gap / 2);
                var result = await askWindow(end.AddDays(1 - windowDays), end);
                if (result.Dates.Count > 0)
                {
                    found = result.Dates.Min();
                }
                else
                {
                    empty = end;
                }
                // Data can reach past the previous empty bound when the history has gaps.
                empty = empty < found ? empty : found.AddDays(-1);
            }
            var note = found.DayNumber - empty.DayNumber <= ToleranceDays
                ? "Earliest date found by bisection; a long gap in the history could hide older data."
                : "Bisection stopped before reaching the tolerance.";
            return new DepthResult(endpoint, windowDays, checks, found, empty, note);
        }
        return new DepthResult(endpoint, windowDays, checks, null, null, "No data found in any tested window.");
    }
}
