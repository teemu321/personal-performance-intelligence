using System.Globalization;
using Dynastream.Fit;
using Garmin.Api;

namespace Cli.Probe;

public sealed record FitFileInfo(int Number, string Container, int DownloadedBytes, bool Decoded);
public sealed record FitFieldPresence(string Message, string Field, string? Units, bool IsDeveloperField, double Presence);
public sealed record FitCheck(string Topic, string Message, bool Found, string Fields);

public sealed class FitReport
{
    public List<FitFileInfo> Files { get; } = [];
    public SortedDictionary<string, int> MessageCounts { get; } = new(StringComparer.Ordinal);
    public List<FitFieldPresence> Fields { get; set; } = [];
    public List<FitCheck> Checks { get; set; } = [];
}

/// <summary>Numeric range of one field. Personal data: written only to the local values file.</summary>
public sealed record FitFieldRange(string Message, string Field, string? Units, double Min, double Average, double Max);

/// <summary>Aggregates field presence over all added FIT files.</summary>
public sealed class FitAnalyzer
{
    private sealed class FieldTotals
    {
        public string? Units { get; init; }
        public bool IsDeveloperField { get; init; }
        public int Messages { get; set; }
        public int Values { get; set; }
        public double Sum { get; set; }
        public double Min { get; set; } = double.MaxValue;
        public double Max { get; set; } = double.MinValue;
    }

    private static readonly string[] DetailedMessages = ["Record", "Lap", "Session"];

    private static readonly (string Topic, string Message, string[] Fragments)[] Topics =
    [
        ("Power", "Record", ["power"]),
        ("Cadence", "Record", ["cadence"]),
        ("Vertical oscillation", "Record", ["verticaloscillation"]),
        ("Ground contact time (stance time)", "Record", ["=stancetime"]),
        ("Stance time percent", "Record", ["stancetimepercent"]),
        ("Step length", "Record", ["steplength"]),
        ("Stride length", "Record", ["stridelength"]),
        ("Enhanced speed", "Record", ["enhancedspeed"]),
        ("Enhanced altitude", "Record", ["enhancedaltitude"]),
        ("Temperature", "Record", ["temperature"]),
        ("Heart rate", "Record", ["=heartrate"]),
        ("Training effect", "Session", ["trainingeffect"]),
        ("VO2max", "Session", ["vo2", "maxmet"]),
        ("Performance condition", "Session", ["performancecondition"]),
        ("Recovery time", "Session", ["recoverytime"])
    ];

    private readonly Dictionary<(string Message, string Field), FieldTotals> _fields = [];
    private readonly HashSet<(string Message, string Field)> _otherFields = [];
    private readonly FitReport _report = new();

    public void Add(byte[] download)
    {
        var fitFiles = FitDownload.FitFiles(download);
        var decoded = fitFiles.Count > 0 && fitFiles.All(Decode);
        _report.Files.Add(new FitFileInfo(_report.Files.Count + 1, FitDownload.Container(download), download.Length, decoded));
    }

    public FitReport BuildReport()
    {
        _report.Fields = [.. _fields
            .OrderBy(f => Array.IndexOf(DetailedMessages, f.Key.Message)).ThenBy(f => f.Key.Field, StringComparer.Ordinal)
            .Select(f => new FitFieldPresence(f.Key.Message, f.Key.Field, f.Value.Units, f.Value.IsDeveloperField,
                Math.Round((double)f.Value.Messages / _report.MessageCounts[f.Key.Message], 3)))];
        _report.Checks = [.. Topics.Select(Check)];
        return _report;
    }

    public List<FitFieldRange> BuildRanges() =>
        [.. _fields.Where(f => f.Value.Values > 0)
            .OrderBy(f => Array.IndexOf(DetailedMessages, f.Key.Message)).ThenBy(f => f.Key.Field, StringComparer.Ordinal)
            .Select(f => new FitFieldRange(f.Key.Message, f.Key.Field, f.Value.Units, f.Value.Min, f.Value.Sum / f.Value.Values, f.Value.Max))];

    private FitCheck Check((string Topic, string Message, string[] Fragments) topic)
    {
        var primary = _fields.Keys.Where(k => k.Message == topic.Message && Matches(k.Field, topic.Fragments)).ToList();
        var elsewhere = _fields.Keys.Concat(_otherFields)
            .Where(k => k.Message != topic.Message && Matches(k.Field, topic.Fragments)).ToList();
        var fields = primary.Select(k => k.Field).Concat(elsewhere.Select(k => $"{k.Message}.{k.Field}")).Order();
        return new FitCheck(topic.Topic, topic.Message, primary.Count > 0, string.Join(", ", fields));
    }

    /// <summary>A leading '=' asks for an exact name; otherwise a part of the name is enough.</summary>
    private static bool Matches(string field, string[] fragments)
    {
        var name = field.Replace("_", "").Replace(" ", "").ToLowerInvariant();
        return fragments.Any(f => f.StartsWith('=') ? name == f[1..] : name.Contains(f));
    }

    private bool Decode(byte[] fit)
    {
        try
        {
            var decoder = new Decode();
            decoder.MesgEvent += (_, e) => AddMessage(e.mesg);
            using var stream = new MemoryStream(fit);
            return decoder.IsFIT(stream) && decoder.Read(stream);
        }
        catch (FitException)
        {
            return false;
        }
    }

    private void AddMessage(Mesg message)
    {
        var messageName = IsUnknown(message.Name) ? $"unknown_{message.Num}" : message.Name;
        _report.MessageCounts[messageName] = _report.MessageCounts.GetValueOrDefault(messageName) + 1;

        foreach (var field in message.Fields)
        {
            var isKnown = IsUnknown(field.Name) == false;
            AddField(messageName, isKnown ? field.Name : $"unknown_{field.Num}", field, isDeveloperField: false, keepRange: isKnown);
        }
        foreach (var field in message.DeveloperFields)
        {
            AddField(messageName, field.Name ?? $"developer_{field.Num}", field, isDeveloperField: true, keepRange: true);
        }
    }

    private void AddField(string message, string name, FieldBase field, bool isDeveloperField, bool keepRange)
    {
        var values = ValidValues(field);
        if (values.Count > 0 && DetailedMessages.Contains(message))
        {
            if (_fields.TryGetValue((message, name), out var totals) == false)
            {
                totals = new FieldTotals { Units = field.Units, IsDeveloperField = isDeveloperField };
                _fields[(message, name)] = totals;
            }
            totals.Messages++;
            // Unknown fields could hold coordinates, so only named non-location fields get a range.
            foreach (var value in keepRange && IsLocationOrTime(name) == false ? values.OfType<double>() : [])
            {
                totals.Values++;
                totals.Sum += value;
                totals.Min = Math.Min(totals.Min, value);
                totals.Max = Math.Max(totals.Max, value);
            }
        }
        else if (values.Count > 0)
        {
            _otherFields.Add((message, name));
        }
    }

    /// <summary>Numeric values as double, others as is. Values equal to the FIT "invalid" marker are left out.</summary>
    private static List<object> ValidValues(FieldBase field)
    {
        var invalid = Fit.BaseType[field.Type & Fit.BaseTypeNumMask].invalidValue;
        var result = new List<object>();
        for (var i = 0; i < field.GetNumValues(); i++)
        {
            var raw = field.GetRawValue(i);
            if (raw is not null && raw.Equals(invalid) == false && field.GetValue(i) is object value)
            {
                result.Add(value is byte[] or string ? value : Convert.ToDouble(value, CultureInfo.InvariantCulture));
            }
        }
        return result;
    }

    private static bool IsUnknown(string? name) => string.IsNullOrEmpty(name) || name.Equals("unknown", StringComparison.OrdinalIgnoreCase);

    private static bool IsLocationOrTime(string name) =>
        name.EndsWith("Lat", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith("Long", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith("Lon", StringComparison.OrdinalIgnoreCase)
        || name.Contains("Position", StringComparison.OrdinalIgnoreCase)
        || name.Contains("Latitude", StringComparison.OrdinalIgnoreCase)
        || name.Contains("Longitude", StringComparison.OrdinalIgnoreCase)
        || name is "Timestamp" or "StartTime";
}
