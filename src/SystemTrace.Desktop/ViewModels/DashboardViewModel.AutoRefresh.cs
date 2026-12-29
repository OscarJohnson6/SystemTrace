using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using SystemTrace.Services;
using SystemTrace.Storage;

namespace SystemTrace.Desktop.ViewModels;

// Auto refresh: when Windows logs something SystemTrace collects, the lists update by themselves.
public sealed partial class DashboardViewModel
{
    private const string AutoRefreshSetting = "ui.auto_refresh";

    private IDisposable? _logWatcher;
    private SignalThrottle? _autoRefreshThrottle;

    // Raised by every other way of loading, so a quiet refresh that started before it doesn't overwrite its newer result.
    private int _loadVersion;

    // Events were stored but not shown, because something else was loading.
    private bool _unshownEvents;

    /// <summary>Off by default: each update costs about half a second of work on one processor core.</summary>
    [ObservableProperty]
    public partial bool AutoRefresh { get; set; }

    /// <summary>False where the system's logs can't be watched, which hides the setting.</summary>
    public bool CanAutoRefresh { get; } = PlatformServices.CanWatchEvents;

    partial void OnAutoRefreshChanged(bool value)
    {
        if (!_loadingSettings)
        {
            _ = TryWriteAsync(store => store.SetSetting(AutoRefreshSetting, value ? "1" : "0"));
        }

        StopWatching();
        if (value)
        {
            var throttle = new SignalThrottle(
                () => Dispatcher.UIThread.InvokeAsync(QuietRefreshAsync), settle: TimeSpan.FromSeconds(1), minimumGap: TimeSpan.FromSeconds(10));
            _autoRefreshThrottle = throttle;
            _logWatcher = PlatformServices.WatchEvents(throttle.Signal);
            if (_initialized)
            {
                throttle.Signal(); // Turned on now: catch up with what was logged since the last refresh.
            }
        }
    }

    private void StopWatching()
    {
        _logWatcher?.Dispose();
        _autoRefreshThrottle?.Dispose();
        (_logWatcher, _autoRefreshThrottle) = (null, null);
    }

    /// <summary>Loads new events without the busy bar, and leaves alone what the user opened, selected or scrolled to.</summary>
    private async Task QuietRefreshAsync()
    {
        if (IsBusy || _overview is null)
        {
            _autoRefreshThrottle?.Signal();
            return;
        }

        var version = _loadVersion;
        var (since, until) = CurrentWindow();
        var (snapshot, unshown) = (_snapshot, _unshownEvents);
        try
        {
            var (added, loaded) = await Task.Run(async () =>
            {
                using var store = HistoryStore.Open(_historyPath);
                var added = await EventOverviewLoader.SyncAsync(store);
                if (added == 0 && !unshown)
                {
                    return (0, null);
                }

                var overview = await EventOverviewLoader.LoadAsync(store, since, until);
                return (added, overview is null ? null : new { Overview = overview, Review = ProblemLoader.Load(store, overview, snapshot), Recorded = CrashesWithRecording(store, overview) });
            });

            _unshownEvents |= added > 0;
            if (loaded is null)
            {
                return;
            }

            if (version != _loadVersion || IsBusy)
            {
                _autoRefreshThrottle?.Signal();
                return;
            }

            (_overview, _review, _crashesWithRecording, _unshownEvents) = (loaded.Overview, loaded.Review, loaded.Recorded, false);
            var day = SelectedColumn >= 0 && SelectedColumn < TimelineColumns.Count ? TimelineColumns[SelectedColumn].Start : (DateTimeOffset?)null;
            var installsShown = _installsShown;
            ShowOverview(loaded.Overview);
            if (day is { } start)
            {
                SelectedColumn = TimelineColumns.ToList().FindIndex(c => c.Start == start);
            }

            if (installsShown != _installsShown)
            {
                _installsShown = installsShown;
                ShowInstallPage();
            }

            Status = $"Updated {Format(DateTimeOffset.Now)}. History: {DisplayPath.Shorten(_historyPath)}";
        }
#pragma warning disable CA1031 // The UI boundary: any failure is shown to the user instead of crashing the app.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Status = $"Auto refresh failed: {ProgramFile.Describe(ex)}";
        }
    }
}
