using SystemTrace.Core.Interfaces;
using SystemTrace.Core.Models;
using SystemTrace.Storage;

namespace SystemTrace.Services;

/// <summary>What the recorder is doing, reported after every sample so a front end can show progress.</summary>
/// <param name="Latest">The most recent sample's values, or null before the first one.</param>
/// <param name="LastSavedAt">When samples were last written to the history; anything after that is still in memory.</param>
/// <param name="Error">Why recording stopped on its own, if it did.</param>
public sealed record RecorderStatus(
    bool IsRecording,
    DateTimeOffset? StartedAt,
    DateTimeOffset? StoppedAt,
    int SampleCount,
    IReadOnlyDictionary<string, double>? Latest,
    DateTimeOffset? LastSavedAt,
    string? Error);

/// <summary>
/// Samples hardware load at a fixed interval and saves it to the history in batches, so the minutes
/// before a crash or freeze can be examined afterwards. Runs on a background thread until stopped.
/// </summary>
/// <remarks>
/// Samples are buffered in memory and written every <see cref="SaveInterval"/>: a sudden power loss
/// can lose at most that much. Writing every sample would cost a disk write per second instead.
/// </remarks>
public sealed class Recorder : IDisposable
{
    public static readonly TimeSpan DefaultInterval = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan DefaultSaveInterval = TimeSpan.FromSeconds(10);

    /// <summary>Samples older than this are deleted, keeping the history's size bounded (about 25 MB per day of recording).</summary>
    public static readonly TimeSpan Retention = TimeSpan.FromHours(24);

    private readonly string _historyPath;
    private readonly Func<IMetricSource> _createSource;
    private readonly IProgress<RecorderStatus>? _progress;
    private CancellationTokenSource? _stop;
    private Task? _loop;

    /// <param name="createSource">Called on the recording thread at each start, so the source lives only while recording.</param>
    public Recorder(
        string historyPath,
        Func<IMetricSource> createSource,
        IProgress<RecorderStatus>? progress,
        TimeSpan? interval = null,
        TimeSpan? saveInterval = null)
    {
        _historyPath = historyPath;
        _createSource = createSource;
        _progress = progress;
        Interval = interval ?? DefaultInterval;
        SaveInterval = saveInterval ?? DefaultSaveInterval;
    }

    public TimeSpan Interval { get; }

    public TimeSpan SaveInterval { get; }

    public bool IsRecording => _loop is { IsCompleted: false };

    public void Start()
    {
        if (IsRecording)
        {
            return;
        }

        _stop?.Dispose();
        _stop = new CancellationTokenSource();
        var token = _stop.Token;
        _loop = Task.Run(() => RecordAsync(token));
    }

    /// <summary>Stops recording and waits until the remaining samples are saved.</summary>
    public async Task StopAsync()
    {
        if (_stop is null || _loop is null)
        {
            return;
        }

        await _stop.CancelAsync().ConfigureAwait(false);
        await _loop.ConfigureAwait(false);
    }

    /// <summary>Synchronous stop for app shutdown, where there is no way to await.</summary>
    public void Dispose()
    {
        _stop?.Cancel();
        _loop?.Wait(TimeSpan.FromSeconds(5));
        _stop?.Dispose();
    }

    // ConfigureAwait(false) throughout: this loop must never need the UI thread, so a UI thread
    // blocked in Dispose() during shutdown cannot deadlock with it.
    private async Task RecordAsync(CancellationToken cancellationToken)
    {
        var startedAt = DateTimeOffset.Now;
        var buffer = new List<MetricSample>();
        var count = 0;
        IReadOnlyDictionary<string, double>? latest = null;
        DateTimeOffset? savedAt = null;
        string? error = null;

        using var store = HistoryStore.Open(_historyPath);
        var session = store.StartRecordingSession(startedAt, Interval);
        store.PruneSamples(startedAt - Retention);
        _progress?.Report(new RecorderStatus(true, startedAt, null, 0, null, null, null));

        try
        {
            using var source = _createSource();
            source.Sample(); // Rate counters need a first reading to compare against.

            using var timer = new PeriodicTimer(Interval);
            var lastSave = startedAt;
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                var now = DateTimeOffset.Now;
                latest = source.Sample();
                buffer.Add(new MetricSample(now, latest));
                count++;

                if (now - lastSave >= SaveInterval)
                {
                    store.SaveSamples(session, buffer);
                    buffer.Clear();
                    store.PruneSamples(now - Retention);
                    lastSave = now;
                    savedAt = now;
                }

                _progress?.Report(new RecorderStatus(true, startedAt, null, count, latest, savedAt, null));
            }
        }
        catch (OperationCanceledException)
        {
            // Stop was requested.
        }
#pragma warning disable CA1031 // A background loop: report why recording stopped instead of losing the exception.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            error = ex.Message;
        }
        finally
        {
            var stoppedAt = DateTimeOffset.Now;
            store.SaveSamples(session, buffer);
            store.FinishRecordingSession(session, stoppedAt);
            _progress?.Report(new RecorderStatus(false, startedAt, stoppedAt, count, latest, buffer.Count > 0 ? stoppedAt : savedAt, error));
        }
    }
}
