using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using SystemTrace.Core.Models;
using SystemTrace.Services;
using SystemTrace.Storage;

namespace SystemTrace.Desktop.ViewModels;

public sealed record RefreshOption(string Label, int Seconds);

// Auto refresh: a running recording's graphs, and the lists when the system logs something SystemTrace collects.
public sealed partial class DashboardViewModel
{
    private const string AutoRefreshSetting = "ui.refresh_seconds";

    private IDisposable? _logWatcher;
    private SignalThrottle? _autoRefreshThrottle;

    // Raised by every other way of loading, so a quiet refresh that started before it doesn't overwrite its newer result.
    private int _loadVersion;

    private sealed record Refreshed(EventOverview Overview, ProblemReview Review, HashSet<DateTimeOffset> Recorded);

    // Events were stored but not shown, because something else was loading.
    private bool _unshownEvents;

    public IReadOnlyList<RefreshOption> RefreshOptions { get; } =
        [new("Off", 0), new("Every 2 seconds", 2), new("Every 10 seconds", 10), new("Every minute", 60)];

    /// <summary>
    /// Off by default. For the logs this is the shortest time between updates, not a timer: the system says when there is
    /// something new, so nothing is read again while nothing happens.
    /// </summary>
    [ObservableProperty]
    public partial RefreshOption SelectedRefresh { get; set; }

    partial void OnSelectedRefreshChanged(RefreshOption value)
    {
        if (!_loadingSettings)
        {
            _ = TryWriteAsync(store => store.SetSetting(AutoRefreshSetting, value.Seconds.ToString(CultureInfo.InvariantCulture)));
        }

        StopWatching();
        var interval = TimeSpan.FromSeconds(value.Seconds);
        Recordings.LiveInterval = value.Seconds == 0 ? null : interval;
        if (value.Seconds > 0)
        {
            var throttle = new SignalThrottle(
                () => Dispatcher.UIThread.InvokeAsync(QuietRefreshAsync), settle: TimeSpan.FromSeconds(1), minimumGap: interval);
            _autoRefreshThrottle = throttle;
            _logWatcher = PlatformServices.Current.WatchEvents(throttle.Signal);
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
            var (added, loaded) = await Task.Run<(int, Refreshed?)>(async () =>
            {
                using var store = HistoryStore.Open(_historyPath);
                if (await EventOverviewLoader.SyncAsync(store) is not var (added, sources) || (added == 0 && !unshown))
                {
                    return (0, null);
                }

                var overview = EventOverviewLoader.Load(store, sources, since, until);
                return (added, new Refreshed(overview, ProblemLoader.Load(store, overview, snapshot), CrashesWithRecording(store, overview)));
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
