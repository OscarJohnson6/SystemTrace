using SystemTrace.Core.Models;

namespace SystemTrace.Storage.Tests;

/// <summary>Runs against a real SQLite file in a temporary folder, deleted afterwards.</summary>
public sealed class HistoryStoreTests : IDisposable
{
    private static readonly DateTimeOffset Time = new(2026, 11, 24, 17, 12, 52, TimeSpan.FromHours(-6));

    private readonly string _folder = Directory.CreateTempSubdirectory("systemtrace-tests-").FullName;

    private string DatabasePath => Path.Combine(_folder, "history.db");

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void EventRoundTripsEveryField()
    {
        var original = new DiagnosticEvent("Microsoft-Windows-WER-SystemErrorReporting", "System", 1001, Time, EventSeverity.Error, EventKind.BugCheckReport)
        {
            RecordId = 125894,
            Subject = "subject",
            Detail = "detail",
            FilePath = @"C:\WINDOWS\Minidump\112426-11703-01.dmp",
            BugCheck = new BugCheck(0x1A, 0x41792, 0xFFFF83811116D1D0, 0x1000000000, 0),
            PowerButtonPressed = true,
            Message = "The computer has rebooted from a bugcheck.",
            Data = new Dictionary<string, string> { ["param1"] = "0x0000001a (...)" },
        };

        using var store = HistoryStore.Open(DatabasePath);
        store.ImportEvents([original]);
        var loaded = Assert.Single(store.GetEvents());

        Assert.Equal(original with { Data = loaded.Data }, loaded);
        Assert.Equal(original.Data, loaded.Data);
        Assert.Equal(original.Timestamp.Offset, loaded.Timestamp.Offset);
    }

    [Fact]
    public void ImportingTheSameEventsAgainAddsNothing()
    {
        var events = Enumerable.Range(0, 3).Select(i => Event(Time.AddMinutes(i), recordId: i)).ToList();

        using var store = HistoryStore.Open(DatabasePath);

        Assert.Equal(3, store.ImportEvents(events));
        Assert.Equal(0, store.ImportEvents(events));
        Assert.Equal(1, store.ImportEvents([.. events, Event(Time.AddHours(1), recordId: 99)]));
        Assert.Equal(4, store.CountEvents());
    }

    [Fact]
    public void HistorySurvivesReopening()
    {
        using (var store = HistoryStore.Open(DatabasePath))
        {
            store.ImportEvents([Event(Time, recordId: 1)]);
            store.AddNote(Time, "Disabled XMP");
        }

        using var reopened = HistoryStore.Open(DatabasePath);
        Assert.Single(reopened.GetEvents());
        Assert.Equal("Disabled XMP", Assert.Single(reopened.GetNotes()).Text);
        Assert.Equal(Time, reopened.GetLatestEventTime());
    }

    [Fact]
    public void GetEventsFiltersByTime()
    {
        using var store = HistoryStore.Open(DatabasePath);
        store.ImportEvents([Event(Time.AddDays(-10), 1), Event(Time, 2)]);

        Assert.Single(store.GetEvents(Time.AddDays(-1)));
    }

    [Fact]
    public void SnapshotIsSavedOnlyWhenTheConfigurationChanges()
    {
        using var store = HistoryStore.Open(DatabasePath);

        Assert.NotNull(store.SaveSnapshotIfChanged(Snapshot(3600, Time)));
        Assert.Null(store.SaveSnapshotIfChanged(Snapshot(3600, Time.AddHours(1))));
        var changed = store.SaveSnapshotIfChanged(Snapshot(2133, Time.AddHours(2)));

        Assert.NotNull(changed);
        Assert.Equal(2, store.GetSnapshots().Count);
        Assert.Equal(2133u, store.LoadSnapshot(changed!.Id)!.MemoryModules[0].ConfiguredSpeedMts);
    }

    [Fact]
    public void ResolutionCanBeSetReplacedAndRemoved()
    {
        using var store = HistoryStore.Open(DatabasePath);
        const string key = "crash:UnexplainedShutdown";

        store.SetResolution(new FindingResolution(key, Time, "Replaced PSU"));
        store.SetResolution(new FindingResolution(key, Time.AddDays(1), "Replaced PSU (corrected date)"));

        Assert.Equal("Replaced PSU (corrected date)", store.GetResolutions()[key].Note);
        Assert.True(store.RemoveResolution(key));
        Assert.False(store.RemoveResolution(key));
        Assert.Empty(store.GetResolutions());
    }

    [Fact]
    public void RecordingSessionKeepsItsSamplesAndCount()
    {
        using var store = HistoryStore.Open(DatabasePath);
        var session = store.StartRecordingSession(Time, TimeSpan.FromSeconds(1));

        store.SaveSamples(session, [Sample(Time.AddSeconds(1), cpu: 12.5), Sample(Time.AddSeconds(2), cpu: 80)]);
        store.SaveSamples(session, [Sample(Time.AddSeconds(3), cpu: 5)]);

        var saved = Assert.Single(store.GetRecordingSessions());
        Assert.Equal(3, saved.SampleCount);
        Assert.Null(saved.StoppedAt);

        store.FinishRecordingSession(session, Time.AddSeconds(4));
        Assert.Equal(Time.AddSeconds(4), store.GetRecordingSessions()[0].StoppedAt);

        var samples = store.GetSamples(Time, Time.AddSeconds(2));
        Assert.Equal([12.5, 80], samples.Select(s => s.Values[MetricNames.CpuTotal]));
        Assert.Equal(Time.AddSeconds(1), samples[0].Timestamp);
    }

    [Fact]
    public void PruningDeletesOnlyOlderSamples()
    {
        using var store = HistoryStore.Open(DatabasePath);
        var session = store.StartRecordingSession(Time, TimeSpan.FromSeconds(1));
        store.SaveSamples(session, [Sample(Time.AddHours(-30), cpu: 1), Sample(Time, cpu: 2)]);

        Assert.Equal(1, store.PruneSamples(Time.AddHours(-24)));
        Assert.Equal(1, store.CountSamples());
    }

    private static MetricSample Sample(DateTimeOffset time, double cpu) =>
        new(time, new Dictionary<string, double> { [MetricNames.CpuTotal] = cpu });

    private static DiagnosticEvent Event(DateTimeOffset time, long recordId) =>
        new("Microsoft-Windows-Kernel-Power", "System", 41, time, EventSeverity.Critical, EventKind.UnexpectedShutdown) { RecordId = recordId };

    private static ConfigurationSnapshot Snapshot(uint speed, DateTimeOffset collectedAt) => new(
        new SystemInfo("PC", null, new OperatingSystemInfo("Windows", null, null, "10.0", "X64"), new CpuInfo(null, 20), new MemoryInfo(null), collectedAt),
        new FirmwareInfo("American Megatrends Inc.", "3201", new DateOnly(2024, 11, 20)),
        [new MemoryModule("ChannelA-DIMM2", "DDR4", 34359738368, speed, speed, 1200, "Corsair", "EXAMPLE-DDR4-3600")],
        [new GpuInfo("NVIDIA GeForce RTX 4060", "32.0.16.2101", "621.01", new DateOnly(2026, 10, 19))]);
}
