using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SystemTrace.Core;
using SystemTrace.Services;
using SystemTrace.Storage;

namespace SystemTrace.Desktop.ViewModels;

/// <summary>The window's tabs, in display order. The number is the TabControl's index; the name is what's saved.</summary>
public enum AppTab
{
    Dashboard = 0,
    Problems = 1,
    Recordings = 2,
    System = 3,
}

// The header's Export button and the current tab. One Export button whose meaning follows the tab, so it always
// says what it exports: the report on the dashboard, the recording shown, or the scan shown.
public sealed partial class DashboardViewModel
{
    private const string TabSetting = "ui.tab";

    /// <summary>
    /// Asks the user where to save, given a suggested file name; returns the chosen path or null if cancelled.
    /// Set by the window: a save dialog is the View's job, deciding what to write is the ViewModel's.
    /// </summary>
    public Func<string, Task<string?>>? ChooseSavePath { get; set; }

    /// <summary>Shared with the other tabs, which are given this same object.</summary>
    public ExportOptions ExportOptions { get; } = new();

    public AppTab CurrentTab => Enum.IsDefined((AppTab)SelectedTab) ? (AppTab)SelectedTab : AppTab.Dashboard;

    public bool IsDashboardTab => CurrentTab == AppTab.Dashboard;

    /// <summary>The dashboard and the problems both cover the chosen period; recordings and scans don't.</summary>
    public bool UsesPeriod => CurrentTab is AppTab.Dashboard or AppTab.Problems;

    private readonly ReportExport _reportExport;
    private readonly ProblemsExport _problemsExport;

    /// <summary>What the Export button exports right now.</summary>
    public IExportSource CurrentExport => CurrentTab switch
    {
        AppTab.Problems => _problemsExport,
        AppTab.Recordings => Recordings,
        AppTab.System => SystemTab,
        _ => _reportExport,
    };

    public string ExportLabel => $"Export {CurrentExport.ExportNoun}...";

    public string SaveLabel => $"Save {CurrentExport.ExportNoun}...";

    /// <summary>Whether the current tab has something to export right now.</summary>
    public bool CanExportCurrent => !IsBusy && CurrentExport.CanExport;

    // Called by the generated SelectedTab setter: refresh everything that depends on the tab, and remember it.
    partial void OnSelectedTabChanged(int value)
    {
        foreach (var name in new[] { nameof(CurrentTab), nameof(IsDashboardTab), nameof(UsesPeriod), nameof(CurrentExport), nameof(ExportLabel), nameof(SaveLabel), nameof(CanExportCurrent) })
        {
            OnPropertyChanged(name);
        }

        if (_initialized && NotSavedNotice is null) // Otherwise every click on a tab would report that it can't be saved.
        {
            var tab = CurrentTab.ToString();
            _ = TryWriteAsync(store => store.SetSetting(TabSetting, tab));
        }
    }

    /// <summary>The tab the app was on when it was last closed.</summary>
    private static AppTab ReadSavedTab(string historyPath)
    {
        try
        {
            using var store = HistoryStore.OpenForReading(historyPath);
            return Enum.TryParse<AppTab>(store.GetSetting(TabSetting), out var tab) && (tab != AppTab.System || DeepScan.IsSupported) ? tab : AppTab.Dashboard;
        }
#pragma warning disable CA1031 // A setting that can't be read just means starting on the dashboard.
        catch (Exception)
#pragma warning restore CA1031
        {
            return AppTab.Dashboard;
        }
    }

    // The tab views' own "can export" changes (a recording or scan gets selected) also change the header button.
    private void WatchExportability(INotifyPropertyChanged tab) =>
        tab.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(IExportSource.CanExport))
            {
                OnPropertyChanged(nameof(CanExportCurrent));
            }
        };

    // Asks the current tab for its export; asking where to save, hiding details and showing errors happen only here.
    [RelayCommand]
    private async Task ExportAsync(CancellationToken cancellationToken)
    {
        var source = CurrentExport;
        if (source.PrepareExport() is not { } export
            || ChooseSavePath is null
            || await ChooseSavePath(export.SuggestedFileName) is not { } path)
        {
            return;
        }

        IsBusy = true;
        Status = $"Writing {source.ExportNoun}...";
        try
        {
            var hide = ExportOptions.HidePersonalDetails;
            // A scan runs on when the user changes tabs, and saves its results only as it finishes them.
            var scanNote = SystemTab.IsScanning && source != Recordings
                ? " A scan is still running, so its results aren't all in this file; export again when it's done."
                : string.Empty;
            var saved = await Task.Run(
                async () =>
                {
                    using var store = HistoryStore.OpenToUpdate(_historyPath);
                    return await export.WriteAsync(store, path, hide, cancellationToken);
                },
                cancellationToken);
            Status = $"{saved}{scanNote} {ExportOptions.Describe(hide)}";
        }
#pragma warning disable CA1031 // The UI boundary: any failure is shown to the user instead of crashing the app.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Status = $"Export failed: {ProgramFile.Describe(ex)}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    // The dashboard's own export: the report for the period shown.
    private sealed class ReportExport(DashboardViewModel dashboard) : IExportSource
    {
        public string ExportNoun => "report";

        public string ExportDescription =>
            "Configuration, crashes, findings, dump analyses, changes, notes and the original log records for the period "
            + "shown, in one file you can share or give to an AI assistant.";

        public bool CanExport => true;

        public PreparedExport PrepareExport()
        {
            var (since, until) = dashboard.CurrentWindow();
            return new PreparedExport(
                ReportExporter.DefaultFileName(DateTimeOffset.Now),
                async (store, path, hide, cancellationToken) =>
                {
                    var result = await ReportExporter.ExportAsync(store, since, until, path, hide, cancellationToken)
                        ?? throw new NotSupportedException("reports need event collection, which isn't implemented on this platform yet.");
                    return $"Saved report to {result.Path} ({ByteSize.Text(result.Bytes)}).";
                });
        }
    }
}
