using System.Globalization;
using System.Text;

namespace Cli.Probe;

public static class ReportWriter
{
    public static string ToMarkdown(ProbeReport r)
    {
        var md = new StringBuilder();
        void Line(FormattableString text) => md.Append(text.ToString(CultureInfo.InvariantCulture)).Append('\n');
        void Section(string title, string? header = null)
        {
            md.Append($"\n## {title}\n\n");
            if (header is not null)
            {
                md.Append($"| {header} |\n|{string.Concat(Enumerable.Repeat("---|", header.Split('|').Length))}\n");
            }
        }
        void FieldTable(IEnumerable<FieldShape> fields)
        {
            md.Append("| Field | Types | Parents | Null | Missing |\n|---|---|---|---|---|\n");
            foreach (var f in fields)
            {
                Line($"| `{f.Path}` | {f.Types.Replace("|", ", ")} | {f.Parents} | {f.NullShare:P0} | {f.MissingShare:P0} |");
            }
        }

        Line($"# Garmin Personal API probe\n\nStarted {r.StartedAt:yyyy-MM-dd HH:mm} UTC. Contains names, types, counts, dates and statuses only.");
        if (r.StoppedBecause is not null)
        {
            Line($"\n**The run stopped early:** {r.StoppedBecause} The results below are partial.");
        }
        foreach (var (step, error) in r.FailedSteps)
        {
            Line($"\n**Step failed:** {step} ({error})");
        }

        Section("1. Token");
        Line($"{(r.Token?.Success == true ? $"Success. Remaining lifetime: {r.Token.RemainingHours?.ToString("F1", CultureInfo.InvariantCulture) ?? "unknown"} h. Plain-text JWT: {YesNo(r.Token.IsPlainTextJwt)}." : "Failed or not attempted.")}");

        Section("2-3. OpenAPI document");
        Line($"{r.EndpointCount} GET endpoints; GET only: {YesNo(r.SpecIsGetOnly)}. Inventory: endpoints.md.");

        Section("4. Smoke test", "Endpoint | Status | Content type | Bytes | Latency ms | Outcome");
        foreach (var s in r.Smoke)
        {
            Line($"| `{s.Endpoint}` | {s.Status?.ToString(CultureInfo.InvariantCulture) ?? "-"} | {s.ContentType} | {s.Bytes} | {s.LatencyMs} | {s.Outcome} |");
        }

        Section("6. History depth");
        if (r.History.Count > 0)
        {
            var offsets = r.History[0].Checks.Select(c => c.Offset).ToList();
            md.Append($"\"yes\" = the window ending that far back holds data. Other statuses than 200 are shown in parentheses.\n\n| Endpoint | Window days | {string.Join(" | ", offsets)} | Earliest data | Note |\n|{string.Concat(Enumerable.Repeat("---|", offsets.Count + 4))}\n");
            foreach (var h in r.History)
            {
                var cells = h.Checks.Select(c => (c.HasData ? "yes" : "no") + (c.Statuses.Any(s => s != 200) ? $" ({string.Join(",", c.Statuses.Distinct())})" : ""));
                Line($"| `{h.Endpoint}` | {h.WindowDays} | {string.Join(" | ", cells)} | {h.EarliestData?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "-"} | {h.Note} |");
            }
        }
        if (r.Activities is { } a)
        {
            Line($"\nActivities: {a.Total} in total, earliest start {a.EarliestStart?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "-"}, {a.RunningLast12Months} runs in the last 12 months, {a.Requests} search requests.\n\n| Activity type | Count |\n|---|---|");
            foreach (var (type, count) in a.CountsByType.OrderByDescending(c => c.Value))
            {
                Line($"| {type} | {count} |");
            }
        }

        Section("7. FIT files");
        if (r.Fit is { } fit)
        {
            foreach (var f in fit.Files)
            {
                Line($"- File {f.Number}: {f.Container}, {f.DownloadedBytes} bytes, decoded: {YesNo(f.Decoded)}");
            }
            md.Append("\n### Requested fields\n\n| Topic | Expected in | Found there | Matching fields (Message.Field when elsewhere) |\n|---|---|---|---|\n");
            foreach (var c in fit.Checks)
            {
                Line($"| {c.Topic} | {c.Message} | {YesNo(c.Found)} | {c.Fields} |");
            }
            md.Append("\n### Message types\n\n| Message | Count |\n|---|---|\n");
            foreach (var (name, count) in fit.MessageCounts)
            {
                Line($"| {name} | {count} |");
            }
            md.Append("\n### Field presence\n\n| Message | Field | Units | Developer field | Presence |\n|---|---|---|---|---|\n");
            foreach (var f in fit.Fields)
            {
                Line($"| {f.Message} | {f.Field} | {f.Units} | {YesNo(f.IsDeveloperField)} | {f.Presence:P1} |");
            }
            md.Append("\nMin/avg/max values are personal data and are only in the local file fit-values.local.md.\n");
        }

        foreach (var (title, item) in new[] { ("8. Weight and body composition", r.Weight), ("9. Daily VO2max", r.Vo2Max) })
        {
            Section(title);
            if (item is not null)
            {
                Line($"`{item.Endpoint}`, {item.From:yyyy-MM-dd} to {item.To:yyyy-MM-dd}: HTTP {item.Status}, {item.Items} items.\n");
                FieldTable(item.Fields);
            }
        }

        Section("10. Rate limits");
        if (r.Rate is { } rate)
        {
            Line($"{rate.TotalRequests} requests in {rate.DurationSeconds:F0} s. Statuses: {string.Join(", ", rate.StatusCounts.Select(s => $"{s.Key}: {s.Value}"))}. Network errors: {rate.NetworkErrors}. Retry-After: {rate.RetryAfter ?? "never seen"}.");
        }

        Section("11. Cost of a live pass-through for 12 months", "Data | Requests | Average latency ms | Estimated time s | Basis");
        foreach (var p in r.PassThrough)
        {
            Line($"| {p.Data} | {p.Requests} | {p.AverageLatencyMs:F0} | {p.EstimatedSeconds:F0} | {p.Basis} |");
        }

        Section("5. Response shapes");
        md.Append("Null and missing shares are relative to the number of parent objects.\n");
        foreach (var shape in r.Shapes)
        {
            md.Append($"\n### `{shape.Endpoint}`\n\n");
            FieldTable(shape.Fields);
        }
        return md.ToString();
    }

    public static string ToMarkdown(IEnumerable<FitFieldRange> ranges)
    {
        var md = new StringBuilder("# FIT value ranges (personal data, do not share)\n\n| Message | Field | Units | Min | Avg | Max |\n|---|---|---|---|---|---|\n");
        foreach (var r in ranges)
        {
            md.Append(string.Create(CultureInfo.InvariantCulture, $"| {r.Message} | {r.Field} | {r.Units} | {r.Min:0.###} | {r.Average:0.###} | {r.Max:0.###} |\n"));
        }
        return md.ToString();
    }

    private static string YesNo(bool value) => value ? "yes" : "no";
}
