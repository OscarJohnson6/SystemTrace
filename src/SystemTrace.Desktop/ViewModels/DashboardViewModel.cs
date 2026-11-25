using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SystemTrace.Core.Analysis;
using SystemTrace.Core.Models;
using SystemTrace.Services;
using SystemTrace.Storage;

namespace SystemTrace.Desktop.ViewModels;

/// <summary>
/// The dashboard's state. It does what the CLI's "events" and "config" commands do (sync,
/// analyze, snapshot) and exposes the results as properties the window binds to. It never
/// touches controls, so the same logic could drive a different layout.
/// </summary>
/// <remarks>
/// [ObservableProperty] and [RelayCommand] are CommunityToolkit.Mvvm source generators: they
/// write the INotifyPropertyChanged plumbing and ICommand wrappers at compile time.
/// </remarks>
public sealed partial class DashboardViewModel : ObservableObject
{
    private const int MaxRecentCrashes = 15;
    private const int MaxRecurringEvents = 12;

    // Set after construction, so choosing the initial window doesn't start a refresh by itself.
    private readonly bool _initialized;

    public DashboardViewModel()
    {
        SelectedWindow = WindowOptions[1];
        _initialized = true;
    }

    public IReadOnlyList<WindowOption> WindowOptions { get; } =
    [
        new("Last 7 days", "7d"),
        new("Last 30 days", "30d"),
        new("Last 90 days", "90d"),
        new("All history", "all"),
    ];

    [ObservableProperty]
    public partial WindowOption SelectedWindow { get; set; }

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    public partial string Status { get; set; } = "Starting...";

    [ObservableProperty]
    public partial string Summary { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool HasAttention { get; set; }

    [ObservableProperty]
    public partial bool HasCrashes { get; set; }

    /// <summary>Recurred findings first, then unresolved crash findings.</summary>
    public ObservableCollection<FindingItem> Attention { get; } = [];

    public ObservableCollection<CrashItem> RecentCrashes { get; } = [];

    public ObservableCollection<FindingItem> RecurringEvents { get; } = [];

    public ObservableCollection<ConfigurationLine> Configuration { get; } = [];

    // Called by the generated SelectedWindow setter whenever the user picks a different window.
    partial void OnSelectedWindowChanged(WindowOption value)
    {
        if (_initialized && RefreshCommand.CanExecute(null))
        {
            _ = RefreshCommand.ExecuteAsync(null);
        }
    }

    [RelayCommand]
    private async Task RefreshAsync(CancellationToken cancellationToken)
    {
        IsBusy = true;
        Status = "Reading system logs and hardware configuration...";
        try
        {
            SinceParser.TryParse(SelectedWindow.Since, DateTimeOffset.Now, out var since);

            // All of this blocks (event log, WMI, SQLite), so it runs on a background thread. After the
            // await, execution continues on the UI thread, where it is safe to update bound properties.
            var (overview, snapshot, databasePath) = await Task.Run(
                async () =>
                {
                    using var store = HistoryStore.Open(HistoryStore.DefaultPath);
                    var overview = await EventOverviewLoader.LoadAsync(store, since, cancellationToken);
                    var snapshot = await PlatformServices.CreateConfigurationProvider().GetSnapshotAsync(cancellationToken);
                    store.SaveSnapshotIfChanged(snapshot);
                    return (overview, snapshot, store.DatabasePath);
                },
                cancellationToken);

            ShowConfiguration(snapshot);
            if (overview is null)
            {
                Summary = "Event collection is not implemented on this platform yet.";
                Status = "Configuration only.";
                return;
            }

            ShowOverview(overview);
            Status = $"Updated {Format(DateTimeOffset.Now)}. History: {databasePath}";
        }
#pragma warning disable CA1031 // The UI boundary: any failure is shown to the user instead of crashing the app.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Status = $"Refresh failed: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void ShowOverview(EventOverview overview)
    {
        var crashes = overview.Analysis.Crashes;
        var byKind = crashes.GroupBy(c => c.Kind).OrderBy(g => g.Key).Select(g => CrashKindText.Count(g.Key, g.Count()));
        var unread = overview.Sources.Where(s => s.Status != EventSourceStatus.Read).Select(s => s.Source).ToList();
        Summary = (crashes.Count == 0 ? "No crashes or unexpected shutdowns" : string.Join(", ", byKind))
            + $" in {SelectedWindow.Label.ToLowerInvariant()}."
            + (unread.Count == 0 ? string.Empty : $" Could not read: {string.Join(", ", unread)}.");

        var findings = overview.Findings;
        Replace(Attention, findings
            .Where(f => f.State == FindingState.Recurred)
            .Concat(findings.Where(f => f.Key.StartsWith("crash:", StringComparison.Ordinal) && f.State == FindingState.Active).OrderByDescending(f => f.Count))
            .Select(ToItem));
        HasAttention = Attention.Count > 0;

        // Incidents covered by a resolution are hidden, as in the CLI.
        var byKey = findings.ToDictionary(f => f.Key, StringComparer.Ordinal);
        Replace(RecentCrashes, crashes
            .Where(c => byKey.GetValueOrDefault(FindingReview.KeyFor(c))?.Resolution is not { } r || c.DetectedAt > r.ResolvedAt)
            .OrderByDescending(c => c.DetectedAt)
            .Take(MaxRecentCrashes)
            .Select(c => new CrashItem(
                Format(c.DetectedAt),
                Describe(c.Kind),
                c.BugCheck?.ToString(),
                string.Join(Environment.NewLine, c.Notes),
                "Evidence: " + string.Join(", ", c.Evidence.Select(e => $"{ShortProvider(e.Provider)} {e.EventId}")))));
        HasCrashes = RecentCrashes.Count > 0;

        Replace(RecurringEvents, findings
            .Where(f => f.Key.StartsWith("event:", StringComparison.Ordinal) && f.State == FindingState.Active)
            .OrderByDescending(f => f.Count)
            .Take(MaxRecurringEvents)
            .Select(ToItem));
    }

    private void ShowConfiguration(ConfigurationSnapshot snapshot)
    {
        var lines = new List<ConfigurationLine>
        {
            new("Hardware", snapshot.System.HardwareModel ?? "Unavailable"),
            new("OS", $"{snapshot.System.OperatingSystem.Name ?? "Unavailable"} {snapshot.System.OperatingSystem.Version}".Trim()),
            new("CPU", snapshot.System.Cpu.Model ?? "Unavailable"),
        };

        if (snapshot.Firmware is { } firmware)
        {
            var date = firmware.ReleaseDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            lines.Add(new("Firmware", string.Join(' ', new[] { firmware.Vendor, firmware.Version, date is null ? null : $"({date})" }.OfType<string>())));
        }

        foreach (var module in snapshot.MemoryModules)
        {
            var parts = new[]
            {
                module.MemoryType,
                module.CapacityBytes is { } bytes ? string.Create(CultureInfo.InvariantCulture, $"{bytes / (1024.0 * 1024 * 1024):F0} GiB") : null,
                module.ConfiguredSpeedMts is { } speed ? string.Create(CultureInfo.InvariantCulture, $"{speed} MT/s") : null,
                module.ConfiguredVoltageMillivolts is { } mv ? string.Create(CultureInfo.InvariantCulture, $"{mv} mV as reported") : null,
                module.PartNumber,
            };
            lines.Add(new($"RAM {module.Slot}", string.Join(", ", parts.OfType<string>())));
        }

        foreach (var gpu in snapshot.Gpus)
        {
            var driver = gpu.VendorDriverVersion is null ? gpu.DriverVersion : $"{gpu.VendorDriverVersion} ({gpu.DriverVersion})";
            lines.Add(new("GPU", $"{gpu.Name}, driver {driver ?? "unavailable"}"));
        }

        Replace(Configuration, lines);
    }

    private static FindingItem ToItem(Finding finding)
    {
        var status = finding.Resolution is not { } resolution
            ? null
            : finding.State == FindingState.Recurred
                ? $"RECURRED: {finding.CountSinceResolved} time(s) since resolved on {resolution.ResolvedAt:yyyy-MM-dd}" + (resolution.Note is null ? string.Empty : $" ({resolution.Note})")
                : $"Resolved {resolution.ResolvedAt:yyyy-MM-dd}";

        return new FindingItem(
            finding.ShortId,
            finding.Title.Replace("Microsoft-Windows-", string.Empty, StringComparison.Ordinal),
            string.Create(CultureInfo.InvariantCulture, $"{finding.Count}x"),
            finding.FirstSeen.Date == finding.LastSeen.Date
                ? $"{finding.FirstSeen.LocalDateTime:yyyy-MM-dd}"
                : $"{finding.FirstSeen.LocalDateTime:yyyy-MM-dd} .. {finding.LastSeen.LocalDateTime:yyyy-MM-dd}",
            status,
            finding.State == FindingState.Recurred);
    }

    // Replacing contents (rather than the collection) keeps the bindings attached to the same object.
    private static void Replace<T>(ObservableCollection<T> collection, IEnumerable<T> items)
    {
        collection.Clear();
        foreach (var item in items)
        {
            collection.Add(item);
        }
    }

    private static string Format(DateTimeOffset time) =>
        time.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    private static string ShortProvider(string provider) =>
        provider.StartsWith("Microsoft-Windows-", StringComparison.Ordinal) ? provider["Microsoft-Windows-".Length..] : provider;

    private static string Describe(CrashKind kind) => CrashKindText.Describe(kind);
}
