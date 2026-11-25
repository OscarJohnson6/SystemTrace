using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using SystemTrace.Core.Models;

namespace SystemTrace.Core.Analysis;

/// <summary>One value that differs between two configuration snapshots.</summary>
/// <param name="Path">JSON-style path, e.g. "memoryModules[0].configuredSpeedMts".</param>
public sealed record ConfigurationChange(string Path, string? Before, string? After);

/// <summary>
/// Compares two configuration snapshots field by field. Works on the JSON form, so any field
/// added to the models later is compared automatically.
/// </summary>
public static class SnapshotDiff
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    // When the snapshot was taken is not a configuration change.
    private static readonly HashSet<string> IgnoredPaths = ["system.collectedAt"];

    public static IReadOnlyList<ConfigurationChange> Compare(ConfigurationSnapshot before, ConfigurationSnapshot after)
    {
        var a = Flatten(JsonSerializer.SerializeToElement(before, Options));
        var b = Flatten(JsonSerializer.SerializeToElement(after, Options));

        return a.Keys.Union(b.Keys, StringComparer.Ordinal)
            .Where(path => !IgnoredPaths.Contains(path))
            .Select(path => new ConfigurationChange(path, a.GetValueOrDefault(path), b.GetValueOrDefault(path)))
            .Where(change => change.Before != change.After)
            .OrderBy(change => change.Path, StringComparer.Ordinal)
            .ToList();
    }

    private static Dictionary<string, string?> Flatten(JsonElement root)
    {
        var values = new Dictionary<string, string?>(StringComparer.Ordinal);
        Visit(root, string.Empty, values);
        return values;
    }

    private static void Visit(JsonElement element, string path, Dictionary<string, string?> values)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    Visit(property.Value, path.Length == 0 ? property.Name : $"{path}.{property.Name}", values);
                }

                break;
            case JsonValueKind.Array:
                var index = 0;
                foreach (var item in element.EnumerateArray())
                {
                    Visit(item, string.Create(CultureInfo.InvariantCulture, $"{path}[{index++}]"), values);
                }

                break;
            case JsonValueKind.Null:
                values[path] = null;
                break;
            case JsonValueKind.String:
                values[path] = element.GetString();
                break;
            default:
                values[path] = element.GetRawText();
                break;
        }
    }
}
