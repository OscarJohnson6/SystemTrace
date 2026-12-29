using System.Text.Json;
using Microsoft.Data.Sqlite;
using SystemTrace.Core.Analysis;
using SystemTrace.Core.Models;

namespace SystemTrace.Storage;

/// <summary>
/// What deep scans found. inventory_items holds each item once, as it was when first seen; inventory_changes gets a row
/// only when a later scan finds it different or gone. A scan is rebuilt from the newest change up to it, or else the item
/// itself. Between two scans a handful of about a thousand items change, so this stores almost nothing per scan.
/// </summary>
internal sealed class ScanItems(SqliteConnection connection, JsonSerializerOptions json)
{
    /// <summary>The version, start setting or file changed: what a person would call an update.</summary>
    private const string Updated = "Updated";

    private const string Removed = "Removed";
    private const string Returned = "Returned";

    /// <summary>Only its running state, date or size changed. Kept so old scans stay exact, but not counted as an update.</summary>
    private const string Detail = "Detail";

    private sealed record Stored(long Id, string Category, string Key, int Copy, string? Json);

    /// <summary>Call inside a transaction, once per scan, in the order they were taken.</summary>
    public void Save(long scanId, IEnumerable<InventoryItem> items, IReadOnlyCollection<InventoryCategory> unreadable)
    {
        var known = Read(scanId).ToDictionary(s => (s.Category, s.Key, s.Copy));
        var seen = new HashSet<long>();
        var copies = new Dictionary<(string, string), int>();
        foreach (var item in items)
        {
            var (category, key) = Identity(item);
            var copy = copies[(category, key)] = copies.GetValueOrDefault((category, key)) + 1;
            var text = JsonSerializer.Serialize(item, json);
            if (!known.TryGetValue((category, key, copy), out var stored))
            {
                Run("INSERT INTO inventory_items (category, key, copy, first_scan_id, json) VALUES ($category, $key, $copy, $scan, $json)",
                    ("$category", category), ("$key", key), ("$copy", copy), ("$scan", scanId), ("$json", text));
                continue;
            }

            seen.Add(stored.Id);
            if (stored.Json != text)
            {
                AddChange(stored.Id, scanId, text, stored.Json is null ? Returned : InventoryDiff.Differs(Parse(stored.Json), item) ? Updated : Detail);
            }
        }

        // A category that couldn't be read says nothing about its items, so they aren't recorded as gone.
        foreach (var gone in known.Values.Where(s => s.Json is not null && !seen.Contains(s.Id) && !unreadable.Any(u => u.ToString() == s.Category)))
        {
            AddChange(gone.Id, scanId, null, Removed);
        }
    }

    public List<InventoryItem> Load(long scanId) => Read(scanId).Where(s => s.Json is not null).Select(s => Parse(s.Json!)).ToList();

    /// <summary>How often each item was updated up to a scan, by <see cref="Identity"/>; items never updated are left out.</summary>
    public Dictionary<(string Category, string Key), int> UpdateCounts(long scanId)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT i.category, i.key, COUNT(*) FROM inventory_changes c JOIN inventory_items i ON i.id = c.item_id
            WHERE c.kind = $kind AND c.scan_id <= $scan GROUP BY i.category, i.key
            """;
        command.Parameters.AddWithValue("$kind", Updated);
        command.Parameters.AddWithValue("$scan", scanId);
        using var reader = command.ExecuteReader();
        var result = new Dictionary<(string, string), int>();
        while (reader.Read())
        {
            result[(reader.GetString(0), reader.GetString(1))] = reader.GetInt32(2);
        }

        return result;
    }

    public static (string Category, string Key) Identity(InventoryItem item) =>
        (item.Category.ToString(), InventoryDiff.StableKey(item).ToUpperInvariant());

    private List<Stored> Read(long scanId)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT i.id, i.category, i.key, i.copy, CASE WHEN c.id IS NULL THEN i.json ELSE c.json END
            FROM inventory_items i
            LEFT JOIN inventory_changes c ON c.id = (SELECT MAX(id) FROM inventory_changes WHERE item_id = i.id AND scan_id <= $scan)
            WHERE i.first_scan_id <= $scan ORDER BY i.id
            """;
        command.Parameters.AddWithValue("$scan", scanId);
        using var reader = command.ExecuteReader();
        var result = new List<Stored>();
        while (reader.Read())
        {
            result.Add(new Stored(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetInt32(3), reader.IsDBNull(4) ? null : reader.GetString(4)));
        }

        return result;
    }

    private void AddChange(long itemId, long scanId, string? text, string kind) =>
        Run("INSERT INTO inventory_changes (item_id, scan_id, kind, json) VALUES ($item, $scan, $kind, $json)",
            ("$item", itemId), ("$scan", scanId), ("$kind", kind), ("$json", (object?)text ?? DBNull.Value));

    private InventoryItem Parse(string text) => JsonSerializer.Deserialize<InventoryItem>(text, json)!;

    private void Run(string sql, params (string Name, object Value)[] parameters)
    {
        using var command = connection.CreateCommand();
#pragma warning disable CA2100 // Only the constant statements above; every value is a parameter.
        command.CommandText = sql;
#pragma warning restore CA2100
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        command.ExecuteNonQuery();
    }
}
