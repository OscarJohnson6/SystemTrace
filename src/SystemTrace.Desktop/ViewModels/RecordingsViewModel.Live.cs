using System.Collections.ObjectModel;
using SystemTrace.Core.Models;
using SystemTrace.Services;
using SystemTrace.Storage;

namespace SystemTrace.Desktop.ViewModels;

// Watching a recording while it runs: its graphs grow at the interval chosen in Settings.
public sealed partial class RecordingsViewModel
{
    private long? _runningId;
    private long? _displayedId;
    private ConfigurationSnapshot? _displayedHardware;

    // What's shown of the running recording: read from the history so far, plus the newest samples it hasn't saved yet.
    private List<MetricSample> _saved = [];
    private List<ProcessSample> _savedProcesses = [];
    private readonly List<MetricSample> _unsaved = [];
    private DateTimeOffset _lastDrawn;
    private bool _drawing;

    /// <summary>How often the graphs of a running recording are redrawn; null leaves them until it stops.</summary>
    public TimeSpan? LiveInterval { get; set; }

    private async Task FollowAsync(RecorderStatus status)
    {
        if (status.SessionId is not { } id)
        {
            return;
        }

        if (_runningId != id)
        {
            _runningId = id;
            _unsaved.Clear();
            _saved = [];
            _savedProcesses = [];
            _lastDrawn = DateTimeOffset.MinValue;
            await LoadSessionsAsync();
            SelectedSession = Sessions.FirstOrDefault(s => s.Id == id);
        }

        if (status is { Latest: { } latest, LatestAt: { } at } && (_unsaved.Count == 0 || _unsaved[^1].Timestamp < at))
        {
            _unsaved.Add(new MetricSample(at, latest));
        }

        _unsaved.RemoveAll(s => s.Timestamp <= status.LastSavedAt);
        if (LiveInterval is { } interval && _displayedId == id && !_drawing && _unsaved.Count + status.VerifiedSaved > 0
            && DateTimeOffset.Now - _lastDrawn >= interval - TimeSpan.FromMilliseconds(500)) // Samples come once a second, never exactly on time.
        {
            await DrawLiveAsync(id);
        }
    }

    private async Task DrawLiveAsync(long id)
    {
        _drawing = true;
        try
        {
            _lastDrawn = DateTimeOffset.Now;
            var from = _saved.Count > 0 ? _saved[^1].Timestamp : (DateTimeOffset?)null;
            var processesFrom = _savedProcesses.Count > 0 ? _savedProcesses[^1].Timestamp : (DateTimeOffset?)null;
            var (samples, processes) = await Task.Run(() =>
            {
                using var store = HistoryStore.Open(historyPath);
                return (store.GetSamplesAfter(id, from), store.GetProcessSamplesAfter(id, processesFrom));
            });
            _saved.AddRange(samples);
            _savedProcesses.AddRange(processes);
            if (_displayedId != id || !IsRecording)
            {
                return; // Something else was opened, or it stopped, while this was loading.
            }

            var last = _saved.Count > 0 ? _saved[^1].Timestamp : DateTimeOffset.MinValue;
            List<MetricSample> all = [.. _saved, .. _unsaved.Where(s => s.Timestamp > last)];
            Subheading = $"Recording now: {all.Count} samples so far.";
            CanExport = _saved.Count > 0;
            Show(all, _recorder!.Interval, _displayedHardware);
            if (processes.Count > 0 || Processes.Count == 0)
            {
                ShowProcesses(_savedProcesses);
            }
        }
#pragma warning disable CA1031 // The UI boundary. The recording itself goes on, and the next redraw tries again.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Subheading = $"The graphs couldn't be updated: {ProgramFile.Describe(ex)}";
        }
        finally
        {
            _drawing = false;
        }
    }

    // The recording ended: show it like any other, complete and ready to export.
    private async Task FinishFollowingAsync()
    {
        var id = _runningId;
        _runningId = null;
        _saved = [];
        _savedProcesses = [];
        _unsaved.Clear();
        await LoadSessionsAsync();
        if (id is not null && _displayedId == id && Sessions.FirstOrDefault(s => s.Id == id) is { } finished)
        {
            await ShowSessionAsync(finished.Session);
        }
    }

    // Item by item, so redrawing doesn't rebuild every chart or move the page.
    private static void Update<T>(ObservableCollection<T> collection, List<T> items)
    {
        for (var i = 0; i < items.Count; i++)
        {
            if (i >= collection.Count)
            {
                collection.Add(items[i]);
            }
            else if (!EqualityComparer<T>.Default.Equals(collection[i], items[i]))
            {
                collection[i] = items[i];
            }
        }

        while (collection.Count > items.Count)
        {
            collection.RemoveAt(collection.Count - 1);
        }
    }
}
