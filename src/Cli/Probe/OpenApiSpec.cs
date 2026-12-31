using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Cli.Probe;

public sealed record EndpointParameter(string Name, string In, bool Required, string Type, string? Default, string? Description);

public sealed record Endpoint(string Path, string Tag, string? Description, IReadOnlyList<EndpointParameter> Parameters, IReadOnlyList<string> Formats)
{
    public const string ActivitySearch = "/activitylist-service/activities/search/activities";
    public const string ActivityDownload = "/download-service/files/activity/{activityId}";
    public const string FitnessAge = "/fitnessage-service/fitnessage/v2/{calendarDate}";
    public const string HrvDaily = "/hrv-service/hrv/daily/{fromDate}/{toDate}";
    public const string SleepDaily = "/sleep-service/sleep/dailySleepSummariesByDate";
    public const string WeightAll = "/weight-service/weight/all/{startDate}/{endDate}";
    public const string Vo2Max = "/metrics-service/metrics/maxmet/daily/{startDate}/{endDate}";

    private const int AssumedMaxDays = 28;
    private static readonly string[] FromNames = ["startDate", "fromDate"];
    private static readonly string[] ToNames = ["endDate", "toDate", "untilDate"];
    private static readonly string[] DayNames = ["calendarDate", "date"];

    public bool IsRange => Path != ActivitySearch && Parameters.Any(p => FromNames.Contains(p.Name));
    public bool IsSingleDate => Parameters.Any(p => DayNames.Contains(p.Name));
    public bool IsDateBased => IsRange || IsSingleDate;

    /// <summary>Maximum range stated in the OpenAPI description, or null when it states none.</summary>
    public int? DocumentedMaxDays
    {
        get
        {
            var match = Regex.Match(Description ?? "", @"maximum of (\d+) (day|year)");
            return match.Success
                ? int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) * (match.Groups[2].Value == "year" ? 365 : 1)
                : null;
        }
    }

    public int WindowDays => IsRange ? DocumentedMaxDays ?? AssumedMaxDays : 1;

    public string FileName => Regex.Replace(Path.Trim('/'), @"[^A-Za-z0-9]+", "_").Trim('_');

    /// <summary>Fills in dates and the activity id. Returns null when a required value is not available.</summary>
    public string? BuildRequest(DateOnly from, DateOnly to, long? activityId, params (string Name, string Value)[] extra)
    {
        var path = Path;
        var query = new List<string>();
        foreach (var parameter in Parameters)
        {
            var value = extra.FirstOrDefault(e => e.Name == parameter.Name).Value
                ?? (Path == ActivitySearch ? null : ValueFor(parameter.Name, from, to, activityId));
            if (value is not null && parameter.In == "path")
            {
                path = path.Replace($"{{{parameter.Name}}}", value);
            }
            else if (value is not null)
            {
                query.Add($"{parameter.Name}={Uri.EscapeDataString(value)}");
            }
            else if (parameter.Required)
            {
                return null;
            }
        }
        return query.Count > 0 ? $"{path}?{string.Join('&', query)}" : path;
    }

    private static string? ValueFor(string name, DateOnly from, DateOnly to, long? activityId) =>
        FromNames.Contains(name) ? Iso(from)
        : ToNames.Contains(name) || DayNames.Contains(name) ? Iso(to)
        : name == "activityId" ? activityId?.ToString(CultureInfo.InvariantCulture)
        : null;

    private static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}

/// <summary>Garmin's OpenAPI document. The public docs page embeds it in its JavaScript bundle.</summary>
public sealed class OpenApiSpec
{
    public const string DocsUrl = "https://developer.garmin.com/gc-developer-program/personal/swagger-docs";
    public const string FileName = "probe-output/garmin-openapi.json";

    public required IReadOnlyList<Endpoint> Endpoints { get; init; }
    public required bool IsGetOnly { get; init; }

    public static string ManualInstructions =>
        $"Open {DocsUrl} in a browser, open developer tools > Network > JS, reload, and find the file whose name starts with "
        + "'component---src-pages-gc-developer-program-personal-swagger-docs-js'. The OpenAPI document is the JSON inside it that starts "
        + $"with {{\"openapi\":. Save that JSON as {FileName} and run the probe again.";

    /// <summary>Uses the saved document when present; otherwise fetches and saves it.</summary>
    public static async Task<OpenApiSpec> LoadAsync(string root, CancellationToken ct)
    {
        var file = Path.Combine(root, FileName);
        if (File.Exists(file))
        {
            return Parse(await File.ReadAllTextAsync(file, ct));
        }
        try
        {
            using var http = new HttpClient();
            var page = await http.GetStringAsync(DocsUrl, ct);
            var script = Regex.Match(page, "src=\"(/component---src-pages-gc-developer-program-personal-swagger-docs-js[^\"]+\\.js)\"").Groups[1].Value;
            var json = ExtractFromScript(await http.GetStringAsync(new Uri(new Uri(DocsUrl), script), ct));
            var spec = Parse(json);
            using var document = JsonDocument.Parse(json);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            await File.WriteAllTextAsync(file, JsonSerializer.Serialize(document.RootElement, ProbeReport.JsonOptions), ct);
            return spec;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidDataException)
        {
            throw new InvalidOperationException($"Could not fetch Garmin's OpenAPI document. {ManualInstructions}", ex);
        }
    }

    /// <summary>Extracts the document from JSON.parse('{"openapi":...}') and undoes the JavaScript string escapes.</summary>
    public static string ExtractFromScript(string script)
    {
        const string marker = "JSON.parse('{\"openapi\"";
        var start = script.IndexOf(marker, StringComparison.Ordinal);
        if (start >= 0)
        {
            var result = new StringBuilder();
            for (var i = start + "JSON.parse('".Length; i < script.Length && script[i] != '\''; i++)
            {
                if (script[i] == '\\')
                {
                    i++;
                    var hexLength = script[i] switch { 'u' => 4, 'x' => 2, _ => 0 };
                    result.Append(hexLength > 0
                        ? (char)Convert.ToInt32(script.Substring(i + 1, hexLength), 16)
                        : script[i] switch { 'n' => '\n', 't' => '\t', 'r' => '\r', 'b' => '\b', 'f' => '\f', var c => c });
                    i += hexLength;
                }
                else
                {
                    result.Append(script[i]);
                }
            }
            return result.ToString();
        }
        throw new InvalidDataException("The OpenAPI document was not found in the page script.");
    }

    public static OpenApiSpec Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var operations = document.RootElement.GetProperty("paths").EnumerateObject()
            .SelectMany(path => path.Value.EnumerateObject().Select(op => (Path: path.Name, Method: op.Name, Operation: op.Value)))
            .Where(o => o.Method is "get" or "post" or "put" or "patch" or "delete")
            .ToList();
        return new OpenApiSpec
        {
            IsGetOnly = operations.All(o => o.Method == "get"),
            Endpoints = [.. operations.Where(o => o.Method == "get").Select(o => ParseEndpoint(o.Path, o.Operation)).OrderBy(e => e.Path, StringComparer.Ordinal)]
        };
    }

    public string ToMarkdown()
    {
        var md = new StringBuilder($"# Garmin Personal API: GET endpoints\n\nGenerated by the probe from [garmin-openapi.json](garmin-openapi.json) ({Endpoints.Count} endpoints). Source: {DocsUrl}\n");
        foreach (var endpoint in Endpoints)
        {
            md.Append($"\n## `{endpoint.Path}`\n\n{endpoint.Description}\n\n- Tag: {endpoint.Tag}\n- Formats: {string.Join(", ", endpoint.Formats)}\n");
            if (endpoint.IsRange)
            {
                md.Append($"- Documented maximum range: {(endpoint.DocumentedMaxDays is int days ? $"{days} days" : "not stated")}\n");
            }
            if (endpoint.Parameters.Count > 0)
            {
                md.Append("\n| Parameter | In | Required | Type | Default | Description |\n|---|---|---|---|---|---|\n");
                foreach (var p in endpoint.Parameters)
                {
                    md.Append($"| {p.Name} | {p.In} | {(p.Required ? "yes" : "no")} | {p.Type} | {p.Default} | {p.Description?.Replace("|", "\\|").ReplaceLineEndings(" ")} |\n");
                }
            }
        }
        return md.ToString();
    }

    private static Endpoint ParseEndpoint(string path, JsonElement operation)
    {
        var parameters = operation.TryGetProperty("parameters", out var list)
            ? list.EnumerateArray().Select(ParseParameter).ToList()
            : [];
        var formats = operation.GetProperty("responses").EnumerateObject()
            .Where(r => r.Name.StartsWith('2') && r.Value.TryGetProperty("content", out _))
            .SelectMany(r => r.Value.GetProperty("content").EnumerateObject().Select(c => c.Name))
            .Distinct().ToList();
        var tag = operation.TryGetProperty("tags", out var tags) ? tags.EnumerateArray().FirstOrDefault().GetString() : null;
        return new Endpoint(path, tag ?? "", Text(operation, "description") ?? Text(operation, "summary"), parameters, formats);
    }

    private static EndpointParameter ParseParameter(JsonElement p)
    {
        var schema = p.GetProperty("schema");
        var type = Text(schema, "format") is string format ? $"{Text(schema, "type")} ({format})" : Text(schema, "type") ?? "";
        return new EndpointParameter(
            p.GetProperty("name").GetString()!,
            p.GetProperty("in").GetString()!,
            p.TryGetProperty("required", out var required) && required.GetBoolean(),
            type,
            schema.TryGetProperty("default", out var value) ? value.ToString() : null,
            Text(p, "description"));
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) ? value.GetString() : null;
}
