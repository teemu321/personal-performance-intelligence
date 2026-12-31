using System.Text.Json;
using System.Text.RegularExpressions;

namespace Cli.Probe;

/// <summary>Shares are relative to the number of parent objects seen.</summary>
public sealed record FieldShape(string Path, string Types, int Parents, double NullShare, double MissingShare);

/// <summary>Describes the structure of a JSON document without any of its values.</summary>
public static partial class ShapeAnalyzer
{
    private sealed class Node
    {
        public HashSet<string> Types { get; } = [];
        public int Seen { get; set; }
        public int Nulls { get; set; }
        public int Objects { get; set; }
        public SortedDictionary<string, Node> Children { get; } = new(StringComparer.Ordinal);
    }

    public static List<FieldShape> Analyze(JsonElement root)
    {
        var node = new Node();
        Visit(root, node);
        var fields = new List<FieldShape>();
        Collect(node, "$", fields);
        return fields;
    }

    private static void Visit(JsonElement element, Node node)
    {
        node.Seen++;
        switch (element.ValueKind)
        {
            case JsonValueKind.Null:
                node.Nulls++;
                break;
            case JsonValueKind.Object:
                node.Types.Add("object");
                node.Objects++;
                foreach (var property in element.EnumerateObject())
                {
                    Visit(property.Value, Child(node, SafeName(property.Name)));
                }
                break;
            case JsonValueKind.Array:
                node.Types.Add("array");
                foreach (var item in element.EnumerateArray())
                {
                    Visit(item, Child(node, "[]"));
                }
                break;
            default:
                node.Types.Add(element.ValueKind is JsonValueKind.True or JsonValueKind.False ? "boolean" : element.ValueKind.ToString().ToLowerInvariant());
                break;
        }
    }

    private static Node Child(Node node, string name) =>
        node.Children.TryGetValue(name, out var child) ? child : node.Children[name] = new Node();

    private static void Collect(Node node, string path, List<FieldShape> fields)
    {
        foreach (var (name, child) in node.Children)
        {
            var isItem = name == "[]";
            var childPath = isItem ? path + "[]" : $"{path}.{name}";
            var parents = isItem ? child.Seen : node.Objects;
            fields.Add(new FieldShape(
                childPath,
                child.Types.Count > 0 ? string.Join("|", child.Types.Order()) : "null",
                parents,
                Math.Round((double)child.Nulls / parents, 3),
                Math.Round((double)Math.Max(0, parents - child.Seen) / parents, 3)));
            Collect(child, childPath, fields);
        }
    }

    /// <summary>Map keys can be data (dates, ids), so anything that is not a plain identifier is masked.</summary>
    private static string SafeName(string name) => Identifier().IsMatch(name) ? name : "{key}";

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_]{0,63}$")]
    private static partial Regex Identifier();
}
