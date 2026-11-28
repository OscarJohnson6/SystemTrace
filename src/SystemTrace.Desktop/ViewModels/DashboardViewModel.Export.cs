using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SystemTrace.Services;
using SystemTrace.Storage;

namespace SystemTrace.Desktop.ViewModels;

/// <summary>The window's tabs, in display order. The number is the TabControl's index; the name is what's saved.</summary>
public enum AppTab
{
    Dashboard = 0,
    Recordings = 1,
    System = 2,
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

    /// <summary>Replace the machine name and user name everywhere in the report, including file paths.</summary>
    [ObservableProperty]
    public partial bool ExportRedacted { get; set; }

    public AppTab CurrentTab => Enum.IsDefined((AppTab)SelectedTab) ? (AppTab)SelectedTab : AppTab.Dashboard;

    public bool IsDashboardTab => CurrentTab == AppTab.Dashboard;

    public bool IsRecordingsTab => CurrentTab == AppTab.Recordings;

    public bool IsSystemTab => CurrentTab == AppTab.System;

    public string ExportLabel => CurrentTab switch
    {
        AppTab.Recordings => "Export recording...",
        AppTab.System => "Export scan...",
        _ => "Export report...",
    };

    /// <summary>Whether the current tab has something to export right now.</summary>
    public bool CanExportCurrent => CurrentTab switch
    {
        AppTab.Recordings => Recordings.CanExport,
        AppTab.System => SystemTab.CanExport,
        _ => !IsBusy,
    };

    // Called by the generated SelectedTab setter: refresh everything that depends on the tab, and remember it.
    partial void OnSelectedTabChanged(int value)
    {
        foreach (var name in new[] { nameof(CurrentTab), nameof(IsDashboardTab), nameof(IsRecordingsTab), nameof(IsSystemTab), nameof(ExportLabel), nameof(CanExportCurrent) })
        {
            OnPropertyChanged(name);
        }

        if (_initialized)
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
            using var store = HistoryStore.Open(historyPath);
            return Enum.TryParse<AppTab>(store.GetSetting(TabSetting), out var tab) ? tab : AppTab.Dashboard;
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
            if (e.PropertyName == "CanExport")
            {
                OnPropertyChanged(nameof(CanExportCurrent));
            }
        };

    [RelayCommand]
    private async Task ExportAsync(CancellationToken cancellationToken)
    {
        if (ChooseSavePath is null || await ChooseSavePath(ReportExporter.DefaultFileName(DateTimeOffset.Now)) is not { } path)
        {
            return;
        }

        IsBusy = true;
        Status = "Writing report...";
        try
        {
            var (since, until) = CurrentWindow();
            var redact = ExportRedacted;
            var result = await Task.Run(
                async () =>
                {
                    using var store = HistoryStore.Open(_historyPath);
                    return await ReportExporter.ExportAsync(store, since, until, path, redact, cancellationToken);
                },
                cancellationToken);

            Status = result is null
                ? "Reports need event collection, which is not implemented on this platform yet."
                : $"Saved report to {result.Path} ({result.Bytes / 1024.0:F0} KB)."
                  + (redact ? " Machine and user names were replaced with [redacted]." : " It contains your machine name, user name and file paths.");
        }
#pragma warning disable CA1031 // The UI boundary: any failure is shown to the user instead of crashing the app.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Status = $"Export failed: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task ExportScanAsync()
    {
        if (!SystemTab.CanExport || ChooseSavePath is null || await ChooseSavePath(SystemTab.DefaultExportName()) is not { } path)
        {
            return;
        }

        try
        {
            Status = $"Saved scan to {await SystemTab.ExportAsync(path)}.";
        }
#pragma warning disable CA1031 // The UI boundary: any failure is shown to the user instead of crashing the app.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Status = $"Export failed: {ex.Message}";
        }
    }
}
