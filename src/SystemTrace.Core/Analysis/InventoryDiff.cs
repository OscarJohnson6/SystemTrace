using System.Text.RegularExpressions;
using SystemTrace.Core.Models;

namespace SystemTrace.Core.Analysis;

/// <summary>What changed between two inventory scans. Pure, so it is tested with made-up scans.</summary>
public static partial class InventoryDiff
{
    /// <summary>
    /// Items are matched by category and key (ignoring case). A matched item counts as changed when its version,
    /// file or setting differs; its state (running or stopped) is ignored, since that changes constantly.
    /// </summary>
    /// <param name="skip">
    /// Categories to leave out because the older or newer scan couldn't read them: a category that failed to load
    /// would otherwise look like everything in it was removed.
    /// </param>
    /// <returns>Removed, then changed, then added; by category and name within each.</returns>
    public static IReadOnlyList<InventoryDifference> Compare(InventorySnapshot older, InventorySnapshot newer, IReadOnlySet<InventoryCategory>? skip = null)
    {
        static (InventoryCategory, string) Id(InventoryItem i) => (i.Category, StableKey(i).ToUpperInvariant());

        bool Included(InventoryItem i) => skip is null || !skip.Contains(i.Category);
        var before = older.Items.Where(Included).GroupBy(Id).ToDictionary(g => g.Key, g => g.First());
        var after = newer.Items.Where(Included).GroupBy(Id).ToDictionary(g => g.Key, g => g.First());

        var removed = before.Where(kv => !after.ContainsKey(kv.Key))
            .Select(kv => new InventoryDifference(kv.Value.Category, InventoryChangeKind.Removed, kv.Value, null));
        var added = after.Where(kv => !before.ContainsKey(kv.Key))
            .Select(kv => new InventoryDifference(kv.Value.Category, InventoryChangeKind.Added, null, kv.Value));
        var changed = after.Where(kv => before.TryGetValue(kv.Key, out var old) && Differs(old, kv.Value))
            .Select(kv => new InventoryDifference(kv.Value.Category, InventoryChangeKind.Changed, before[kv.Key], kv.Value));

        return removed.Concat(changed).Concat(added)
            .OrderBy(d => d.Kind switch { InventoryChangeKind.Removed => 0, InventoryChangeKind.Changed => 1, _ => 2 })
            .ThenBy(d => d.Category)
            .ThenBy(d => d.Item.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>A change in words, e.g. "version 3.1 → 3.2" or "start mode Manual → Disabled".</summary>
    public static string Describe(InventoryDifference difference)
    {
        if (difference is not { Kind: InventoryChangeKind.Changed, Before: { } old, After: { } now })
        {
            return difference.Item.Version is { } version ? $"version {version}" : string.Empty;
        }

        var parts = new List<string>();
        if (!Same(old.Version, now.Version))
        {
            parts.Add($"version {old.Version ?? "unknown"} → {now.Version ?? "unknown"}");
        }

        if (!Same(old.Setting, now.Setting))
        {
            parts.Add($"{old.Setting ?? "unknown"} → {now.Setting ?? "unknown"}");
        }

        if (!Same(ComparablePath(old), ComparablePath(now)))
        {
            parts.Add($"file {old.Path ?? "unknown"} → {now.Path ?? "unknown"}");
        }

        return string.Join("; ", parts);
    }

    /// <summary>Changed in a way a person would call an update; see <see cref="Compare"/>.</summary>
    public static bool Differs(InventoryItem a, InventoryItem b) =>
        !Same(a.Version, b.Version) || !Same(a.Setting, b.Setting) || !Same(ComparablePath(a), ComparablePath(b));

    /// <summary>
    /// The key that stays the same across sign-ins. Windows runs some services once per signed-in user, as copies named
    /// with a random suffix ("CaptureService_3fa7bd5") that changes at every sign-in; without this, every reboot would
    /// look like dozens of services removed and added.
    /// </summary>
    public static string StableKey(InventoryItem item) =>
        item.Category == InventoryCategory.Service ? PerUserServiceSuffix().Replace(item.Key, string.Empty) : item.Key;

    // Some tools (CPU-Z) load their driver from a randomly named file each run; for drivers only the folder is compared.
    private static string? ComparablePath(InventoryItem item) =>
        item.Category == InventoryCategory.Driver && item.Path is { } path ? Path.GetDirectoryName(path) : item.Path;

    [GeneratedRegex("_[0-9a-f]{4,8}$", RegexOptions.IgnoreCase)]
    private static partial Regex PerUserServiceSuffix();

    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
