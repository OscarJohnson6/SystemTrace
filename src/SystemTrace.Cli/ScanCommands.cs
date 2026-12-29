using System.Globalization;
using SystemTrace.Core.Analysis;
using SystemTrace.Core.Models;
using SystemTrace.Services;
using SystemTrace.Storage;

namespace SystemTrace.Cli;

/// <summary>"scan" (the deep scan) and "inventory" (look at saved scans).</summary>
internal static class ScanCommands
{
    public static async Task<int> ScanAsync(bool noDumps, bool noSymbolServer, string? historyPath, CancellationToken cancellationToken)
    {
        if (!DeepScan.IsSupported)
        {
            await Console.Error.WriteLineAsync(DeepScan.UnsupportedMessage);
            return 2;
        }

        var path = historyPath ?? HistoryStore.DefaultPath;
        Console.WriteLine(noDumps || PlatformServices.Current.CrashDumps is null
            ? "Scanning drivers, programs, services and startup entries..."
            : "Scanning drivers, programs, services and startup entries, and analyzing new crash dumps at the same time...");

        // Both parts report from their own threads; Console.WriteLine is safe to call from either.
        var inventory = new Progress<InventoryProgress>(p => Console.WriteLine($"  [inventory] {p.Step}"));
        var dumps = new Progress<DumpAnalysisProgress>(p => Console.WriteLine($"  [dumps]     {p.Message}"));
        var result = await DeepScan.RunAsync(path, new DeepScanOptions(!noDumps, !noSymbolServer), inventory, dumps, cancellationToken);

        Console.WriteLine();
        Console.WriteLine($"Saved scan #{result.Saved.Id}: {Counts(result.Inventory)}.");
        foreach (var problem in result.Inventory.Problems)
        {
            Console.WriteLine($"  NOTE: {problem}");
        }

        if (result.Dumps is { } run)
        {
            Console.WriteLine(run.Problem is not null
                ? $"Crash dumps: {run.Problem}"
                : $"Crash dumps: analyzed {run.Analyzed} new, {run.WithDebugger} with the debugger. See them with: systemtrace dumps");
        }

        Console.WriteLine();
        WriteDifferences(result.Previous, result.Differences);
        return 0;
    }

    public static async Task<int> InventoryAsync(long? id, string? category, string? outputPath, bool redact, string? historyPath)
    {
        using var store = History.OpenForReading(historyPath);
        var entries = store.GetInventories();
        if (id is null)
        {
            if (entries.Count == 0)
            {
                Console.WriteLine(DeepScan.IsSupported ? "No scans yet. Run: systemtrace scan" : $"No scans. {DeepScan.UnsupportedMessage}");
            }

            foreach (var entry in entries)
            {
                Console.WriteLine($"  #{entry.Id,-4} {TextFormat.DateTime(entry.TakenAt)}");
            }

            return 0;
        }

        if (DeepScan.Compare(store, id.Value) is not { } comparison)
        {
            await Console.Error.WriteLineAsync($"There is no scan #{id}. List them with: systemtrace inventory");
            return 2;
        }

        if (outputPath is not null)
        {
            Console.WriteLine($"Wrote {await ScanExporter.ExportAsync(store, comparison, outputPath, redact)}.");
            return 0;
        }

        var snapshot = comparison.Snapshot;
        Console.WriteLine($"Scan #{comparison.Entry.Id}, {TextFormat.DateTime(snapshot.TakenAt)}: {snapshot.WindowsVersion}");
        Console.WriteLine($"  {Counts(snapshot)}");
        Console.WriteLine();

        if (category is null)
        {
            WriteDifferences(comparison.Previous, comparison.Differences);
            Console.WriteLine();
            Console.WriteLine("List one category with --category drivers|programs|services|startup.");
            return 0;
        }

        if (ParseCategory(category) is not { } chosen)
        {
            await Console.Error.WriteLineAsync("Unknown category. Use drivers, programs, services or startup.");
            return 2;
        }

        foreach (var item in snapshot.Items.Where(i => i.Category == chosen).OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase))
        {
            var facts = new[]
            {
                item.Version,
                item.Publisher,
                item.Date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                item.Setting,
                item.State,
            }.OfType<string>();
            Console.WriteLine($"  {item.Name}");
            Console.WriteLine($"      {string.Join(", ", facts)}");
        }

        return 0;
    }

    private static void WriteDifferences(SnapshotEntry? previous, IReadOnlyList<InventoryDifference> differences)
    {
        if (previous is null)
        {
            Console.WriteLine("This is the first scan, so there's nothing to compare yet. Scan again later (for example after installing or updating something) to see what changed.");
            return;
        }

        Console.WriteLine($"Since scan #{previous.Id} ({TextFormat.DateTime(previous.TakenAt)}):");
        if (differences.Count == 0)
        {
            Console.WriteLine("  Nothing changed.");
            return;
        }

        // Windows' own drivers and services change version with every Windows update; count them rather than list them.
        var microsoft = differences.Where(d => PlatformServices.Current.Inventory?.MarksMicrosoftParts == true && d.Kind == InventoryChangeKind.Changed && d.Item.IsMicrosoft).ToList();
        foreach (var d in differences.Except(microsoft))
        {
            var what = InventoryDiff.Describe(d);
            Console.WriteLine($"  {d.Kind,-8} {Singular(d.Category),-15} {d.Item.Name}{(what.Length == 0 ? string.Empty : $": {what}")}");
        }

        if (microsoft.Count > 0)
        {
            Console.WriteLine($"  Changed  {microsoft.Count} of Microsoft's own components, which Windows updates and adjusts itself.");
        }
    }

    private static string Counts(InventorySnapshot snapshot) =>
        string.Join(", ", snapshot.Items.GroupBy(i => i.Category).OrderBy(g => g.Key).Select(g =>
            $"{g.Count()} {Plural(g.Key)}" + (g.Any(i => i.State is not null) ? $" ({g.Count(i => i.State == "Running")} running)" : string.Empty)));

    private static InventoryCategory? ParseCategory(string text) => text.ToLowerInvariant() switch
    {
        "drivers" or "driver" => InventoryCategory.Driver,
        "programs" or "program" => InventoryCategory.Program,
        "updates" or "update" => InventoryCategory.WindowsUpdate,
        "services" or "service" => InventoryCategory.Service,
        "startup" => InventoryCategory.Startup,
        _ => null,
    };

    internal static string Plural(InventoryCategory category) => category switch
    {
        InventoryCategory.Driver => "drivers",
        InventoryCategory.Program => "programs",
        InventoryCategory.WindowsUpdate => "Windows updates",
        InventoryCategory.Service => "services",
        _ => "startup entries",
    };

    private static string Singular(InventoryCategory category) => category switch
    {
        InventoryCategory.Driver => "driver",
        InventoryCategory.Program => "program",
        InventoryCategory.WindowsUpdate => "Windows update",
        InventoryCategory.Service => "service",
        _ => "startup entry",
    };
}
