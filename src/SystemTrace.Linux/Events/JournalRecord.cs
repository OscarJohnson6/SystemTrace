using System.Globalization;
using System.Text;
using System.Text.Json;

namespace SystemTrace.Linux.Events;

/// <summary>One record of systemd's journal, as "journalctl -o json" prints it.</summary>
/// <param name="Sequence">The journal's own number for the record, from its cursor.</param>
internal sealed record JournalRecord(DateTimeOffset Time, string BootId, long Sequence, IReadOnlyDictionary<string, string> Fields)
{
    public string? this[string field] => Fields.GetValueOrDefault(field);

    public string Message => this["MESSAGE"] ?? string.Empty;

    public bool IsKernel => this["_TRANSPORT"] == "kernel";

    /// <returns>Null for a line that isn't a complete record; nothing is guessed from half of one.</returns>
    public static JournalRecord? Parse(string line)
    {
        try
        {
            using var json = JsonDocument.Parse(line);
            if (json.RootElement.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var fields = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var property in json.RootElement.EnumerateObject())
            {
                if (Text(property.Value) is { } text)
                {
                    fields[property.Name] = text;
                }
            }

            return fields.TryGetValue("__REALTIME_TIMESTAMP", out var time)
                && long.TryParse(time, NumberStyles.None, CultureInfo.InvariantCulture, out var microseconds)
                && fields.TryGetValue("_BOOT_ID", out var boot)
                && Number(fields.GetValueOrDefault("__CURSOR")) is { } sequence
                ? new JournalRecord(DateTimeOffset.UnixEpoch.AddTicks(microseconds * TimeSpan.TicksPerMicrosecond).ToLocalTime(), boot, sequence, fields)
                : null;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    // Usually text. Text that isn't valid UTF-8 comes as an array of bytes, and a repeated field as an array of texts.
    private static string? Text(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Array when value.GetArrayLength() == 0 => null,
        JsonValueKind.Array when value[0].ValueKind == JsonValueKind.String => value[0].GetString(),
        JsonValueKind.Array when value.EnumerateArray().All(b => b.ValueKind == JsonValueKind.Number && b.TryGetByte(out _)) =>
            Encoding.UTF8.GetString(value.EnumerateArray().Select(b => b.GetByte()).ToArray()),
        _ => null,
    };

    // "s=...;i=1a2b;b=...": i is the number, in hexadecimal. Older versions of systemd print it only here.
    private static long? Number(string? cursor) =>
        cursor?.Split(';').FirstOrDefault(p => p.StartsWith("i=", StringComparison.Ordinal)) is { } part
        && long.TryParse(part.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var number)
            ? number
            : null;
}
