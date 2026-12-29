using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SystemTrace.Core;
using SystemTrace.Core.Analysis;
using SystemTrace.Core.Models;
using SystemTrace.Services;
using SystemTrace.Storage;

namespace SystemTrace.Desktop.ViewModels;

public sealed record ScanItem(long Id, string Title);

/// <param name="Kind">"Added", "Removed" or "Changed".</param>
/// <param name="What">e.g. "version 3.1.0.0 → 3.2.0.0".</param>
public sealed record DifferenceItem(string Kind, string Category, string Name, string What, bool IsDriver)
{
    public bool HasWhat => What.Length > 0;
}

/// <summary>One row of the inventory table. Text columns for display, with typed values alongside for sorting.</summary>
/// <param name="State">"Running" or "Stopped" for drivers and services; null for other categories.</param>
/// <param name="Date">Install date (programs) or file date (drivers); sorts as a date, not as text.</param>
/// <param name="SizeBytes">Sorts by real size; <see cref="SizeText"/> is what's shown.</param>
public sealed record InventoryRow(
    string Name, string? State, string? Version, string? Publisher, DateOnly? Date, long? SizeBytes, string? StartMode, string? Path, bool IsMicrosoft)
{
    public bool IsRunning => State == "Running";

    public bool IsNotRunning => State is not null && !IsRunning;

    public string DateText => Date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? string.Empty;

    public string SizeText => SizeBytes is { } bytes ? ByteSize.Text(bytes) : string.Empty;
}
public sealed record CategoryOption(InventoryCategory Category, string Label);

/// <summary>
/// The System tab: run a deep scan (inventory plus crash dump analysis, side by side), and browse saved scans:
/// what changed since the scan before, and everything installed at that time.
/// </summary>
public sealed partial class SystemViewModel(string historyPath) : ObservableObject, IExportSource
{
    /// <summary>Inventory parts take a few seconds each (drivers and updates are the slow ones); dumps about 45 s each until measured.</summary>
    public ProgressTracker Scan { get; } = new(defaultSecondsPerItem: 4);

    public ProgressTracker DumpProgress { get; } = new(defaultSecondsPerItem: 45);

    /// <summary>Raised after a scan, so the dashboard can show new dump analyses.</summary>
    public event EventHandler? ScanCompleted;

    [ObservableProperty]
    public partial bool AnalyzeDumps { get; set; } = PlatformServices.Current.CrashDumps is not null;

    public bool OffersDumpAnalysis { get; } = PlatformServices.Current.CrashDumps is not null;

    public bool MarksMicrosoftParts { get; } = PlatformServices.Current.Inventory?.MarksMicrosoftParts == true;

    [ObservableProperty]
    public partial bool UseSymbolServer { get; set; } = true;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RunScanCommand))]
    public partial bool IsScanning { get; set; }

    [ObservableProperty]
    public partial string? ScanStatus { get; set; }

    private const string FailureSetting = "scan.failure";

    /// <summary>
    /// The last failed scan, until the user presses OK. It's kept in the history, because a failed scan leaves nothing
    /// in the list: without this, reopening the app would look as if the scan had never run.
    /// </summary>
    [ObservableProperty]
    public partial string? ScanFailure { get; set; }

    [RelayCommand]
    private Task DismissScanFailureAsync() => SetScanFailureAsync(null);

    private async Task SetScanFailureAsync(string? message)
    {
        ScanFailure = message;
        try
        {
            await Task.Run(() =>
            {
                using var store = HistoryStore.Open(historyPath);
                store.SetSetting(FailureSetting, message ?? string.Empty);
            });
        }
#pragma warning disable CA1031 // The history itself may be what failed; the message is still on screen.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }

    public ObservableCollection<ScanItem> Scans { get; } = [];

    [ObservableProperty]
    public partial ScanItem? SelectedScan { get; set; }

    [ObservableProperty]
    public partial bool HasScans { get; set; }

    [ObservableProperty]
    public partial string Heading { get; set; } = "No scan selected";

    [ObservableProperty]
    public partial string Summary { get; set; } = string.Empty;

    public ObservableCollection<DifferenceItem> Differences { get; } = [];

    [ObservableProperty]
    public partial string DifferencesSummary { get; set; } = string.Empty;

    public IReadOnlyList<CategoryOption> Categories { get; } =
    [
        new(InventoryCategory.Driver, "Drivers"),
        new(InventoryCategory.Program, "Programs"),
        new(InventoryCategory.Service, "Services"),
        new(InventoryCategory.Startup, "Startup"),
    ];

    [ObservableProperty]
    public partial CategoryOption? SelectedCategory { get; set; }

    /// <summary>Show only items whose name, publisher or file contains this text.</summary>
    [ObservableProperty]
    public partial string Filter { get; set; } = string.Empty;

    /// <summary>Hide Microsoft's own entries, which are most of the drivers and services.</summary>
    [ObservableProperty]
    public partial bool HideMicrosoft { get; set; } = PlatformServices.Current.Inventory?.MarksMicrosoftParts == true;

    public ObservableCollection<InventoryRow> Items { get; } = [];

    [ObservableProperty]
    public partial string ItemsSummary { get; set; } = string.Empty;

    /// <summary>Raised after <see cref="Items"/> was filled, so the table can fit its columns to what is in them.</summary>
    public event EventHandler? ItemsShown;

    private InventoryComparison? _shown;

    public bool CanExport => _shown is not null;

    partial void OnSelectedScanChanged(ScanItem? value)
    {
        if (value is not null)
        {
            _ = ShowScanAsync(value.Id);
        }
    }

    partial void OnSelectedCategoryChanged(CategoryOption? value)
    {
        OnPropertyChanged(nameof(CategoryHasState));
        ShowItems();
    }

    partial void OnFilterChanged(string value) => ShowItems();

    partial void OnHideMicrosoftChanged(bool value) => ShowItems();

    partial void OnRunningOnlyChanged(bool value) => ShowItems();

    /// <summary>
    /// Drivers and services: show only those running. Windows ships drivers for hardware this PC doesn't have, and
    /// many services start only when needed, so most installed ones are stopped, which is normal.
    /// </summary>
    [ObservableProperty]
    public partial bool RunningOnly { get; set; } = true;

    /// <summary>The category shown has a running state (drivers and services), so the running filter applies.</summary>
    public bool CategoryHasState => SelectedCategory?.Category is InventoryCategory.Driver or InventoryCategory.Service;

    public async Task LoadScansAsync()
    {
        var (entries, failure) = await Task.Run(() =>
        {
            using var store = HistoryStore.OpenForReading(historyPath);
            return (store.GetInventories(), store.GetSetting(FailureSetting));
        });
        ScanFailure ??= failure;

        var selected = SelectedScan?.Id;
        Scans.Clear();
        foreach (var entry in entries.OrderByDescending(e => e.TakenAt))
        {
            Scans.Add(new ScanItem(entry.Id, $"#{entry.Id}  {Format(entry.TakenAt)}"));
        }

        HasScans = Scans.Count > 0;
        SelectedScan = Scans.FirstOrDefault(s => s.Id == selected) ?? Scans.FirstOrDefault();
    }

    [RelayCommand(CanExecute = nameof(CanRunScan))]
    private async Task RunScanAsync(CancellationToken cancellationToken)
    {
        IsScanning = true;
        ScanStatus = null;
        Scan.Start("Starting...");
        if (AnalyzeDumps)
        {
            DumpProgress.Start("Checking for new crash dumps...");
        }

        // Progress<T> made here reports on the UI thread, whichever worker thread the report comes from.
        var inventoryProgress = new Progress<InventoryProgress>(p => Scan.Report(p.Step, p.Done, p.Total));
        var dumpProgress = new Progress<DumpAnalysisProgress>(p => DumpProgress.Report(p.Message, p.Done, p.Total));
        try
        {
            var result = await DeepScan.RunAsync(
                historyPath, new DeepScanOptions(AnalyzeDumps, UseSymbolServer), inventoryProgress, dumpProgress, cancellationToken);

            var dumps = result.Dumps switch
            {
                null => string.Empty,
                { Problem: { } problem } => $" Crash dumps: {problem}",
                { Analyzed: 0 } => " No new crash dumps to analyze.",
                { } run => $" Analyzed {run.Analyzed} crash dump(s), {run.WithDebugger} with the debugger; see the Problems tab.",
            };
            ScanStatus = $"Saved scan #{result.Saved.Id}.{dumps}";
            SelectedScan = null;
            await LoadScansAsync();
            ScanCompleted?.Invoke(this, EventArgs.Empty);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            ScanStatus = "The scan was stopped, so nothing from it was saved.";
        }
#pragma warning disable CA1031 // The UI boundary: any failure is shown to the user instead of crashing the app.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            await SetScanFailureAsync($"The scan on {Format(DateTimeOffset.Now)} failed, so nothing from it was saved: {ProgramFile.Describe(ex)}");
        }
        finally
        {
            Scan.Stop();
            DumpProgress.Stop();
            IsScanning = false;
        }
    }

    private bool CanRunScan() => !IsScanning && DeepScan.IsSupported;

    public string ExportNoun => "scan";

    public string ExportDescription =>
        "The scan shown: every driver, program, service and startup entry in it, and what changed since the scan before.";

    public PreparedExport? PrepareExport() => _shown is not { } scan
        ? null
        : new PreparedExport(
            string.Create(CultureInfo.InvariantCulture, $"systemtrace-scan-{scan.Entry.Id}-{scan.Entry.TakenAt.LocalDateTime:yyyyMMdd-HHmmss}.json"),
            async (store, path, hide, cancellationToken) =>
                $"Saved scan #{scan.Entry.Id} to {await ScanExporter.ExportAsync(store, scan, path, hide, cancellationToken)}.");

    private async Task ShowScanAsync(long id)
    {
        var comparison = await Task.Run(() =>
        {
            using var store = HistoryStore.OpenForReading(historyPath);
            return DeepScan.Compare(store, id);
        });
        _shown = comparison;
        OnPropertyChanged(nameof(CanExport));
        if (comparison is null)
        {
            return;
        }

        var snapshot = comparison.Snapshot;
        Heading = $"Scan #{comparison.Entry.Id}, {Format(snapshot.TakenAt)}";
        Summary = string.Join(", ", Categories.Select(c =>
            {
                var items = snapshot.Items.Where(i => i.Category == c.Category).ToList();
                var running = items.Count(i => i.State == "Running");
                return $"{items.Count} {c.Label.ToLowerInvariant()}" + (items.Any(i => i.State is not null) ? $" ({running} running)" : string.Empty);
            }))
            + (snapshot.WindowsVersion is null ? string.Empty : $"{Environment.NewLine}{snapshot.WindowsVersion}")
            + string.Concat(snapshot.Problems.Select(p => $"{Environment.NewLine}{p}"));

        // Windows' own components change version with every Windows update: counted, not listed.
        var microsoft = comparison.Differences.Where(d => MarksMicrosoftParts && d.Kind == InventoryChangeKind.Changed && d.Item.IsMicrosoft).ToList();
        Differences.Clear();
        foreach (var d in comparison.Differences.Except(microsoft))
        {
            Differences.Add(new DifferenceItem(
                d.Kind.ToString(), Categories.First(c => c.Category == d.Category).Label, d.Item.Name, InventoryDiff.Describe(d) + UpdateText(d, comparison), d.Category == InventoryCategory.Driver));
        }

        var since = comparison.Previous is { } p ? $"since scan #{p.Id} ({Format(p.TakenAt)})" : string.Empty;
        DifferencesSummary = comparison.Previous is null
            ? "This is the first scan, so there's nothing to compare yet. Scan again later, for example after installing or updating something, and this will list what was added, removed or changed."
            : (microsoft.Count, Differences.Count) switch
            {
                (0, 0) => $"Nothing changed {since}.",
                (var own, 0) => $"Nothing changed {since}, apart from {own} of Microsoft's own components. That's normal: Windows updates and adjusts them itself.",
                (0, var others) => $"{Changes(others)} {since}:",
                var (own, others) => $"{Changes(others)} {since}, not counting {own} of Microsoft's own components:",
            };

        SelectedCategory ??= Categories[0];
        ShowItems();
    }

    private static string UpdateText(InventoryDifference difference, InventoryComparison scan) =>
        difference.Kind == InventoryChangeKind.Changed && scan.UpdateCount(difference.Item) is > 1 and var count ? $" (changed {count} times since the first scan)" : string.Empty;

    private static string Changes(int count) => count == 1 ? "1 change" : $"{count} changes";

    private void ShowItems()
    {
        Items.Clear();
        if (_shown is null || SelectedCategory is not { } category)
        {
            return;
        }

        var all = _shown.Snapshot.Items.Where(i => i.Category == category.Category).ToList();
        var shown = all
            .Where(i => !HideMicrosoft || !i.IsMicrosoft)
            .Where(i => !RunningOnly || i.State is null || i.State == "Running")
            .Where(i => Filter.Length == 0
                || i.Name.Contains(Filter, StringComparison.OrdinalIgnoreCase)
                || i.Publisher?.Contains(Filter, StringComparison.OrdinalIgnoreCase) == true
                || i.Path?.Contains(Filter, StringComparison.OrdinalIgnoreCase) == true)
            .OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var item in shown)
        {
            Items.Add(new InventoryRow(item.Name, item.State, item.Version, item.Publisher, item.Date, item.SizeBytes, item.Setting, item.Path, item.IsMicrosoft));
        }

        var hidden = new List<string>();
        if (HideMicrosoft)
        {
            hidden.Add("Microsoft's own");
        }

        var anyStopped = all.Any(i => i.State is not null and not "Running");
        if (RunningOnly && anyStopped)
        {
            hidden.Add("stopped ones");
        }

        ItemsSummary = $"Showing {shown.Count} of {all.Count}" + (hidden.Count == 0 ? "." : $" ({string.Join(" and ", hidden)} hidden).")
            + (anyStopped
                ? " Stopped is normal: many only start when needed, and some drivers are for hardware this PC doesn't have."
                : string.Empty);

        ItemsShown?.Invoke(this, EventArgs.Empty);
    }

    private static string Format(DateTimeOffset time) =>
        time.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
}
