using SystemTrace.Core.Interfaces;
using SystemTrace.Core.Models;
using SystemTrace.Desktop.ViewModels;
using SystemTrace.Services;
using SystemTrace.Storage;

namespace SystemTrace.Desktop.Tests;

/// <summary>The Recordings tab without a window: made-up sensors, a fast recorder and a temporary history.</summary>
public sealed class LiveRecordingTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("systemtrace-live-").FullName;

    private string DatabasePath => Path.Combine(_folder, "history.db");

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public Task GraphsGrowWhileRecordingAndEndComplete() => UiThread.RunAsync(async () =>
    {
        using var tab = Open();
        tab.LiveInterval = TimeSpan.Zero;

        tab.StartRecordingCommand.Execute(null);
        await UiThread.UntilAsync(() => tab.Charts.Count == 1 && tab.Charts[0].Values.Count >= 3, "a graph of the running recording");
        var early = tab.Charts[0].Values.Count;
        await UiThread.UntilAsync(() => tab.Charts[0].Values.Count > early + 3, "the graph growing");

        Assert.Equal("Recording now", Assert.Single(tab.Sessions).Detail);
        Assert.False(tab.Sessions[0].OffersDelete);
        Assert.StartsWith("Recording #1 since", tab.RecordingStatus, StringComparison.Ordinal);

        // Saved and not yet saved samples are joined: each exactly once, in order.
        var shown = tab.Charts[0].Values;
        Assert.Equal(shown.Order().Distinct(), shown);

        await StopAsync(tab);

        using var store = HistoryStore.Open(DatabasePath);
        Assert.Equal(store.CountSamples(), tab.Charts[0].Values.Count);
        Assert.True(tab.CanExport);
        Assert.True(tab.Sessions[0].OffersDelete);
    });

    [Fact]
    public Task WithoutAutoRefreshTheGraphsAppearWhenItStops() => UiThread.RunAsync(async () =>
    {
        using var tab = Open();

        tab.StartRecordingCommand.Execute(null);
        await UiThread.UntilAsync(() => tab.Subheading.Contains("turn on auto refresh", StringComparison.Ordinal), "the hint about auto refresh");
        await UiThread.UntilAsync(() => tab.RecordingStatus.Contains("verified on disk", StringComparison.Ordinal), "a first save");

        // Opened again while it runs: what's saved so far, and the text must say so. It doesn't grow by itself.
        await tab.ShowSessionAsync(tab.Sessions[0].Session);
        Assert.StartsWith("Recording now: the first", tab.Subheading, StringComparison.Ordinal);
        var shown = Assert.Single(tab.Charts).Values.Count;
        await Task.Delay(300);
        Assert.Equal(shown, tab.Charts[0].Values.Count);

        await StopAsync(tab);
        Assert.True(tab.Charts[0].Values.Count > shown);
    });

    [Fact]
    public Task AnotherRecordingStaysOpenWhileOneRuns() => UiThread.RunAsync(async () =>
    {
        long old;
        using (var store = HistoryStore.Open(DatabasePath))
        {
            var start = DateTimeOffset.Now.AddDays(-1);
            old = store.StartRecordingSession(start, TimeSpan.FromSeconds(1));
            store.SaveSamples(old, [Sample(start, 1), Sample(start.AddSeconds(1), 2)]);
            store.FinishRecordingSession(old, start.AddSeconds(2));
        }

        using var tab = Open();
        tab.LiveInterval = TimeSpan.Zero;
        tab.StartRecordingCommand.Execute(null);
        await UiThread.UntilAsync(() => tab.Charts.Count == 1, "the running recording's graph");

        tab.SelectedSession = tab.Sessions.Single(s => s.Id == old);
        await UiThread.UntilAsync(() => tab.Heading.StartsWith($"Recording #{old},", StringComparison.Ordinal), "the old recording");
        await Task.Delay(300); // Several redraws' worth of time.
        Assert.Equal([1.0, 2.0], tab.Charts[0].Values);

        await StopAsync(tab);
        Assert.Equal([1.0, 2.0], tab.Charts[0].Values);
    });

    [Fact]
    public Task DeletingAsksFirstAndEmptiesTheView() => UiThread.RunAsync(async () =>
    {
        using var tab = Open();
        tab.LiveInterval = TimeSpan.Zero;
        tab.StartRecordingCommand.Execute(null);
        await UiThread.UntilAsync(() => tab.Charts.Count == 1, "a graph");
        await StopAsync(tab);
        var item = tab.Sessions[0];

        tab.AskDeleteCommand.Execute(item);
        Assert.True(item.IsConfirmingDelete);
        tab.KeepSessionCommand.Execute(item);
        Assert.False(item.IsConfirmingDelete);

        await tab.DeleteSessionCommand.ExecuteAsync(item);
        Assert.Empty(tab.Sessions);
        Assert.Empty(tab.Charts);
        Assert.False(tab.CanExport);
        Assert.Contains("#1 was deleted", tab.Heading, StringComparison.Ordinal);
    });

    [Fact]
    public Task AHistoryThatCannotBeOpenedIsExplained() => UiThread.RunAsync(async () =>
    {
        Directory.CreateDirectory(DatabasePath); // A folder where the file should be.
        using var tab = Open();

        tab.StartRecordingCommand.Execute(null);
        await UiThread.UntilAsync(() => !tab.IsRecording, "the recording giving up");

        Assert.StartsWith("Stopped because of an error:", tab.RecordingStatus, StringComparison.Ordinal);
        Assert.DoesNotContain("#", tab.RecordingStatus, StringComparison.Ordinal);
        Assert.True(tab.CanStartRecording);
    });

    private RecordingsViewModel Open() => new(DatabasePath, progress => new Recorder(
        DatabasePath, () => new RisingSource(), progress, TimeSpan.FromMilliseconds(30), TimeSpan.FromMilliseconds(120)));

    private static async Task StopAsync(RecordingsViewModel tab)
    {
        await tab.StopRecordingCommand.ExecuteAsync(null);
        await UiThread.UntilAsync(() => !tab.IsRecording && tab.Sessions.All(s => s.Detail != "Recording now") && !tab.Subheading.StartsWith("Recording now", StringComparison.Ordinal), "the finished recording");
    }

    private static MetricSample Sample(DateTimeOffset at, double cpu) => new(at, new Dictionary<string, double> { [MetricNames.CpuTotal] = cpu });

    // Every reading is higher than the last, so a missing, repeated or misplaced sample shows.
    private sealed class RisingSource : IMetricSource
    {
        private int _calls;

        public IReadOnlyDictionary<string, double> Sample() => new Dictionary<string, double> { [MetricNames.CpuTotal] = ++_calls * 0.01 };

        public void Dispose()
        {
        }
    }
}
