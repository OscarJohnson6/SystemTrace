using System.Collections.Concurrent;
using System.Diagnostics;
using SystemTrace.Core.Interfaces;
using SystemTrace.Core.Models;
using SystemTrace.Storage;

namespace SystemTrace.Services.Tests;

/// <summary>Drives the recorder with a fake metric source and a fast interval, against a temporary database.</summary>
public sealed class RecorderTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("systemtrace-recorder-").FullName;

    private string DatabasePath => Path.Combine(_folder, "history.db");

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public async Task AHistoryThatCannotBeOpenedIsReportedAndClosingStillWorks()
    {
        Directory.CreateDirectory(DatabasePath); // A folder where the file should be, so opening must fail.
        var recorder = new Recorder(DatabasePath, () => throw new InvalidOperationException("never reached"), progress: null);
        recorder.Start();

        var error = await Assert.ThrowsAsync<IOException>(recorder.StopAsync);

        Assert.Contains(DatabasePath, error.Message, StringComparison.Ordinal);
        recorder.Dispose(); // Must not throw the same error again.
    }

    [Fact]
    public async Task EverySampleIsSavedWhenRecordingStops()
    {
        var statuses = new StatusLog();
        var recorder = new Recorder(DatabasePath, () => new FakeSource(), statuses, TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(60));

        recorder.Start();
        Assert.True(recorder.IsRecording);
        await WaitUntilAsync(() => statuses.LastOrNull?.SampleCount > 3);
        await recorder.StopAsync();
        Assert.False(recorder.IsRecording);

        using var store = HistoryStore.Open(DatabasePath);
        var session = Assert.Single(store.GetRecordingSessions());
        var final = statuses.Last;

        Assert.False(final.IsRecording);
        Assert.Null(final.Error);
        Assert.True(final.SampleCount > 3, $"Expected several samples, got {final.SampleCount}.");
        Assert.Equal(final.SampleCount, session.SampleCount);
        Assert.Equal(final.SampleCount, store.CountSamples());
        Assert.Equal(final.SampleCount, final.VerifiedSaved);
        Assert.Equal(Path.GetFullPath(DatabasePath), final.DatabasePath);
        Assert.NotNull(session.StoppedAt);
    }

    [Fact]
    public async Task SamplesAreSavedWhileRecordingNotOnlyAtTheEnd()
    {
        // The point of saving in batches: if the PC loses power, earlier samples are already on disk.
        var recorder = new Recorder(DatabasePath, () => new FakeSource(), null, TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(60));

        recorder.Start();
        long savedWhileRunning = 0;
        await WaitUntilAsync(() =>
        {
            using var store = HistoryStore.Open(DatabasePath);
            savedWhileRunning = store.CountSamples();
            return savedWhileRunning > 0;
        });

        Assert.True(recorder.IsRecording);
        await recorder.StopAsync();
        Assert.True(savedWhileRunning > 0, "No samples were saved before stopping.");
    }

    [Fact]
    public async Task ProgramsAreSavedAlongsideTheSamples()
    {
        var statuses = new StatusLog();
        var recorder = new Recorder(
            DatabasePath, () => new FakeSource(), statuses, TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(60), () => new FakeProcesses(), TimeSpan.FromMilliseconds(40));

        recorder.Start();
        await WaitUntilAsync(() => statuses.LastOrNull?.SampleCount > 8);
        await recorder.StopAsync();

        using var store = HistoryStore.Open(DatabasePath);
        var saved = store.GetProcessSamples(DateTimeOffset.MinValue, DateTimeOffset.MaxValue);
        Assert.NotEmpty(saved);
        Assert.All(saved, s => Assert.Equal("game", Assert.Single(s.Processes).Name));
    }

    [Fact]
    public async Task AFailingSourceStopsRecordingAndReportsWhy()
    {
        var statuses = new StatusLog();
        var recorder = new Recorder(DatabasePath, () => new FakeSource(failAfter: 3), statuses, TimeSpan.FromMilliseconds(20));

        recorder.Start();
        await WaitUntilAsync(() => !recorder.IsRecording);

        Assert.False(recorder.IsRecording);
        Assert.Equal("sensor went away", statuses.Last.Error);
    }

    [Fact]
    public async Task RecordingSurvivesOtherWritersOnTheSameDatabase()
    {
        // The dashboard writes (event import, snapshots, notes) through its own connections while a recording runs.
        var statuses = new StatusLog();
        var recorder = new Recorder(DatabasePath, () => new FakeSource(), statuses, TimeSpan.FromMilliseconds(10), TimeSpan.FromMilliseconds(30));
        recorder.Start();

        for (var i = 0; i < 40; i++)
        {
            using var other = HistoryStore.Open(DatabasePath);
            other.ImportEvents([new DiagnosticEvent("p", "System", 1, DateTimeOffset.Now, EventSeverity.Error, EventKind.ServiceFailure) { RecordId = i }]);
            other.AddNote(DateTimeOffset.Now, $"note {i}");
            await Task.Delay(10);
        }

        await recorder.StopAsync();

        using var store = HistoryStore.Open(DatabasePath);
        Assert.Null(statuses.Last.Error);
        Assert.Equal(statuses.Last.SampleCount, store.CountSamples());
        Assert.Equal(40, store.GetNotes().Count);
    }

    // Waits for the event itself instead of a fixed time: a busy build machine can be many times slower than a PC.
    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var waited = Stopwatch.StartNew();
        while (!condition() && waited.Elapsed < TimeSpan.FromSeconds(20))
        {
            await Task.Delay(20);
        }
    }

    private sealed class FakeProcesses : IProcessSource
    {
        private bool _started;

        public IReadOnlyList<ProcessUsage>? Sample()
        {
            var first = !_started;
            _started = true;
            return first ? null : [new ProcessUsage("game", 1, 50, 1024, null)];
        }

        public void Dispose()
        {
        }
    }

    private sealed class FakeSource(int failAfter = int.MaxValue) : IMetricSource
    {
        private int _calls;

        public IReadOnlyDictionary<string, double> Sample()
        {
            if (++_calls > failAfter)
            {
                throw new InvalidOperationException("sensor went away");
            }

            return new Dictionary<string, double> { [MetricNames.CpuTotal] = _calls };
        }

        public void Dispose()
        {
        }
    }

    // Progress<T> would post to a synchronization context; tests want every report recorded immediately.
    private sealed class StatusLog : IProgress<RecorderStatus>
    {
        private readonly ConcurrentQueue<RecorderStatus> _statuses = new();

        public RecorderStatus Last => _statuses.Last();

        public RecorderStatus? LastOrNull => _statuses.LastOrDefault();

        public void Report(RecorderStatus value) => _statuses.Enqueue(value);
    }
}
