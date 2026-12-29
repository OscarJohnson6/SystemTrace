using System.Runtime.Versioning;
using SystemTrace.Core.Analysis;
using SystemTrace.Core.Models;
using SystemTrace.Storage;
using SystemTrace.Windows.Inventory;

namespace SystemTrace.Services;

/// <param name="AnalyzeDumps">Also copy and analyze new crash dumps (asks for administrator permission if there are new ones).</param>
/// <param name="UseSymbolServer">Let the debugger download Windows symbols from Microsoft.</param>
public sealed record DeepScanOptions(bool AnalyzeDumps, bool UseSymbolServer);

/// <summary>Progress of the inventory part: what it's reading, and parts done of parts total.</summary>
public sealed record InventoryProgress(string Step, int Done, int Total);

/// <param name="Saved">The new scan's id and time.</param>
/// <param name="Previous">The scan before it, if any, which <paramref name="Differences"/> compares against.</param>
/// <param name="Dumps">The dump analysis run, when it was requested.</param>
public sealed record DeepScanResult(
    SnapshotEntry Saved,
    InventorySnapshot Inventory,
    SnapshotEntry? Previous,
    IReadOnlyList<InventoryDifference> Differences,
    DumpAnalysisRun? Dumps);

/// <summary>A saved scan and how it differs from the scan before it.</summary>
public sealed record InventoryComparison(SnapshotEntry Entry, InventorySnapshot Snapshot, SnapshotEntry? Previous, IReadOnlyList<InventoryDifference> Differences)
{
    /// <summary>How often an item was updated since the first scan, this one included.</summary>
    public Func<InventoryItem, int> UpdateCount { get; init; } = _ => 0;
}

/// <summary>
/// The deep scan: saves an inventory of the system (drivers, programs, updates, services, startup entries) and, at
/// the same time, analyzes new crash dumps. The two are independent, so each runs on its own thread-pool thread
/// (<see cref="Task.Run(Func{Task})"/>) and the scan waits for both: the debugger's minutes overlap the inventory's
/// seconds instead of adding to them. Each opens its own database connection, since a SQLite connection must not be
/// shared between threads.
/// </summary>
public static class DeepScan
{
    public static bool IsSupported => OperatingSystem.IsWindows();

    public static async Task<DeepScanResult> RunAsync(
        string historyPath,
        DeepScanOptions options,
        IProgress<InventoryProgress>? inventoryProgress,
        IProgress<DumpAnalysisProgress>? dumpProgress,
        CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("The deep scan is only implemented on Windows so far.");
        }

        return await RunOnWindowsAsync(historyPath, options, inventoryProgress, dumpProgress, cancellationToken);
    }

    [SupportedOSPlatform("windows")]
    private static async Task<DeepScanResult> RunOnWindowsAsync(
        string historyPath,
        DeepScanOptions options,
        IProgress<InventoryProgress>? inventoryProgress,
        IProgress<DumpAnalysisProgress>? dumpProgress,
        CancellationToken cancellationToken)
    {
        var windows = await PlatformServices.CreateSystemInfoProvider().GetSystemInfoAsync(cancellationToken);
        var windowsVersion = $"{windows.OperatingSystem.Name} {windows.OperatingSystem.Version}".Trim();

        var inventoryTask = Task.Run(() => CollectInventory(windowsVersion, inventoryProgress, cancellationToken), cancellationToken);
        var dumpTask = options.AnalyzeDumps
            ? Task.Run(
                () => DumpsOrProblemAsync(async () =>
                {
                    using var dumpStore = HistoryStore.Open(historyPath);
                    var status = DumpAnalysisService.GetStatus(dumpStore);
                    var copyEngine = status.Debugger is { WinDbgPackageFolder: not null };
                    return await DumpAnalysisService.RunAsync(
                        dumpStore, copyEngine, options.UseSymbolServer, reanalyze: false, dumpProgress, cancellationToken);
                }),
                cancellationToken)
            : Task.FromResult<DumpAnalysisRun?>(null);

        await Task.WhenAll(inventoryTask, dumpTask);

        using var store = HistoryStore.Open(historyPath);
        var inventory = await inventoryTask;
        var saved = store.SaveInventory(inventory);
        var comparison = Compare(store, saved.Id)!;
        return new DeepScanResult(saved, inventory, comparison.Previous, comparison.Differences, await dumpTask);
    }

    /// <summary>
    /// The inventory doesn't depend on the dumps, so a failure there is reported beside the saved inventory instead of
    /// discarding it. Cancelling still stops the whole scan.
    /// </summary>
    internal static async Task<DumpAnalysisRun?> DumpsOrProblemAsync(Func<Task<DumpAnalysisRun>> analyze)
    {
        try
        {
            return await analyze();
        }
#pragma warning disable CA1031 // Any failure is shown to the user as this part's problem.
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            return new DumpAnalysisRun(0, 0, $"The analysis failed: {ProgramFile.Describe(ex)}");
        }
    }

    /// <summary>A saved scan compared with the one before it; null if there's no scan with that id.</summary>
    public static InventoryComparison? Compare(HistoryStore store, long id)
    {
        var entries = store.GetInventories();
        var index = entries.FindIndex(e => e.Id == id);
        if (index < 0 || store.LoadInventory(id) is not { } snapshot)
        {
            return null;
        }

        var previousEntry = index > 0 ? entries[index - 1] : null;
        if (previousEntry is null || store.LoadInventory(previousEntry.Id) is not { } previous)
        {
            return new InventoryComparison(entries[index], snapshot, null, []);
        }

        // Windows updates were collected by early scans only; comparing them with later scans would show them all removed.
        var skip = snapshot.Unreadable.Concat(previous.Unreadable).Append(InventoryCategory.WindowsUpdate).ToHashSet();
        return new InventoryComparison(entries[index], snapshot, previousEntry, InventoryDiff.Compare(previous, snapshot, skip)) { UpdateCount = store.GetUpdateCounts(id) };
    }

    [SupportedOSPlatform("windows")]
    private static InventorySnapshot CollectInventory(string windowsVersion, IProgress<InventoryProgress>? progress, CancellationToken cancellationToken) =>
        WindowsInventoryProvider.Collect(
            windowsVersion,
            progress is null ? null : new SyncProgress<(string Step, int Done, int Total)>(p => progress.Report(new InventoryProgress(p.Step, p.Done, p.Total))),
            cancellationToken);

    // Forwards reports straight through: the outer IProgress already marshals to whichever thread it belongs to.
    private sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
