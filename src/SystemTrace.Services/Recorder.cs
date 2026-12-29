using SystemTrace.Core.Analysis;
using SystemTrace.Core.Interfaces;
using SystemTrace.Core.Models;
using SystemTrace.Storage;

namespace SystemTrace.Services;

/// <summary>What the recorder is doing, reported after every sample so a front end can show progress.</summary>
/// <param name="Latest">The most recent sample's values, or null before the first one.</param>
/// <param name="LastSavedAt">When samples were last written to the history; anything after that is still in memory.</param>
/// <param name="VerifiedSaved">
/// How many samples a separate connection can see in the database for this session: what is actually
/// on disk, as opposed to what the recorder believes it wrote.
/// </param>
/// <param name="DatabasePath">The file being written to.</param>
/// <param name="Error">Why recording stopped on its own, if it did.</param>
public sealed record RecorderStatus(
    bool IsRecording,
    DateTimeOffset? StartedAt,
    DateTimeOffset? StoppedAt,
    int SampleCount,
    IReadOnlyDictionary<string, double>? Latest,
    DateTimeOffset? LastSavedAt,
    int VerifiedSaved,
    string DatabasePath,
    string? Error)
{
    /// <summary>The recording's number in the history; null if the history couldn't be opened.</summary>
    public long? SessionId { get; init; }

    /// <summary>When <see cref="Latest"/> was taken.</summary>
    public DateTimeOffset? LatestAt { get; init; }
}

/// <summary>
/// Samples hardware load at a fixed interval and saves it to the history in batches, so the minutes
/// before a crash or freeze can be examined afterwards. Runs on a background thread until stopped.
/// </summary>
/// <remarks>
/// Samples are buffered in memory and written every <see cref="SaveInterval"/>: a sudden power loss
/// can lose at most that much. Writing every sample would cost a disk write per second instead.
/// After each write the count is read back through a separate connection, so a write that didn't
/// reach the file is reported instead of silently lost.
/// </remarks>
public sealed class Recorder : IDisposable
{
    public static readonly TimeSpan DefaultInterval = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan DefaultSaveInterval = TimeSpan.FromSeconds(10);

    /// <summary>How often the busiest programs are recorded. Reading every process costs more than the hardware counters.</summary>
    public static readonly TimeSpan ProcessInterval = TimeSpan.FromSeconds(5);

    /// <summary>This program, as the process list names it: always recorded, so what recording itself costs is never hidden.</summary>
    public static string? OwnName { get; } = Path.GetFileNameWithoutExtension(Environment.ProcessPath);

    private readonly string _historyPath;
    private readonly Func<IMetricSource> _createSource;
    private readonly IProgress<RecorderStatus>? _progress;
    private readonly Func<IProcessSource?>? _createProcessSource;
    private readonly TimeSpan _processInterval;
    private CancellationTokenSource? _stop;
    private Task? _loop;

    /// <param name="createSource">Called on the recording thread at each start, so the source lives only while recording.</param>
    /// <param name="processInterval">Only tests change it from <see cref="ProcessInterval"/>.</param>
    /// <param name="createProcessSource">Per-program usage, sampled every <see cref="ProcessInterval"/>; null (or returning null) to skip it.</param>
    public Recorder(
        string historyPath,
        Func<IMetricSource> createSource,
        IProgress<RecorderStatus>? progress,
        TimeSpan? interval = null,
        TimeSpan? saveInterval = null,
        Func<IProcessSource?>? createProcessSource = null,
        TimeSpan? processInterval = null)
    {
        _processInterval = processInterval ?? ProcessInterval;
        _createProcessSource = createProcessSource;
        _historyPath = Path.GetFullPath(historyPath);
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

    /// <summary>
    /// Synchronous stop for app shutdown, where there is no way to await. Never throws: a recording that failed has
    /// already said so through its status and <see cref="StopAsync"/>.
    /// </summary>
    public void Dispose()
    {
        _stop?.Cancel();
        try
        {
            _loop?.Wait(TimeSpan.FromSeconds(5));
        }
        catch (AggregateException)
        {
        }

        _stop?.Dispose();
        _stop = null; // Closing twice does nothing the second time.
    }

    // ConfigureAwait(false) throughout: this loop must never need the UI thread, so a UI thread
    // blocked in Dispose() during shutdown cannot deadlock with it.
    private async Task RecordAsync(CancellationToken cancellationToken)
    {
        var startedAt = DateTimeOffset.Now;
        var buffer = new List<MetricSample>();
        var processBuffer = new List<ProcessSample>();
        var count = 0;
        var verified = 0;
        IReadOnlyDictionary<string, double>? latest = null;
        DateTimeOffset? latestAt = null;
        DateTimeOffset? savedAt = null;
        long? sessionId = null;
        string? error = null;

        using var store = OpenOrReport();
        var session = store.StartRecordingSession(startedAt, Interval);
        sessionId = session;
        Report(true, null);

        try
        {
            using var source = _createSource();
            source.Sample(); // Rate counters need a first reading to compare against.
            using var processes = _createProcessSource?.Invoke();
            processes?.Sample();
            var lastProcessSample = startedAt;

            using var timer = new PeriodicTimer(Interval);
            var lastSave = startedAt;
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                var now = DateTimeOffset.Now;
                latest = source.Sample();
                latestAt = now;
                buffer.Add(new MetricSample(now, latest));
                count++;

                if (processes is not null && now - lastProcessSample >= _processInterval)
                {
                    lastProcessSample = now;
                    if (processes.Sample() is { } all)
                    {
                        processBuffer.Add(new ProcessSample(now, ProcessAnalysis.Busiest(all, alwaysKeep: OwnName)));
                    }
                }

                if (now - lastSave >= SaveInterval)
                {
                    store.SaveSamples(session, buffer);
                    buffer.Clear();
                    store.SaveProcessSamples(session, processBuffer);
                    processBuffer.Clear();
                    lastSave = now;
                    savedAt = now;
                    verified = VerifySaved(session, count);
                }

                Report(true, null);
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
            error = ProgramFile.Describe(ex);
        }
        finally
        {
            var stoppedAt = DateTimeOffset.Now;
            try
            {
                store.SaveSamples(session, buffer);
                store.SaveProcessSamples(session, processBuffer);
                store.FinishRecordingSession(session, stoppedAt);
                if (buffer.Count > 0)
                {
                    savedAt = stoppedAt;
                }

                verified = VerifySaved(session, count);
            }
#pragma warning disable CA1031 // Same: the final save failing must be reported, not thrown from a finally block.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                error ??= ProgramFile.Describe(ex);
            }

            Report(false, stoppedAt);
        }

        HistoryStore OpenOrReport()
        {
            try
            {
                return HistoryStore.Open(_historyPath);
            }
            catch (Exception ex)
            {
                error = ProgramFile.Describe(ex);
                Report(false, DateTimeOffset.Now);
                throw;
            }
        }

        void Report(bool recording, DateTimeOffset? stopped) =>
            _progress?.Report(new RecorderStatus(recording, startedAt, stopped, count, latest, savedAt, verified, _historyPath, error) { SessionId = sessionId, LatestAt = latestAt });
    }

    /// <summary>
    /// Reads the session's stored count through a new connection, as any other program would see the file.
    /// </summary>
    /// <exception cref="InvalidOperationException">The database doesn't hold what was written.</exception>
    private int VerifySaved(long session, int expected)
    {
        using var check = HistoryStore.Open(_historyPath);
        var stored = check.GetSessionSampleCount(session);
        if (stored != expected)
        {
            throw new InvalidOperationException(stored < 0
                ? $"Recording session {session} is missing from {_historyPath} after saving."
                : $"{expected} samples were saved but {_historyPath} holds {stored} for this recording.");
        }

        return stored;
    }
}
