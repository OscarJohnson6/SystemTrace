using System.Diagnostics;
using Microsoft.Data.Sqlite;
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
            Change = new SystemChange(ChangeType.DriverInstalled, "IOMap", null, Minor: false),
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
    public void ChangeHistoryHoldsEveryChangeAndWhereEachLogStarts()
    {
        using var store = HistoryStore.Open(DatabasePath);
        var change = Event(Time.AddDays(2), 3) with { Kind = EventKind.SystemChange, Change = new SystemChange(ChangeType.ProgramInstalled, "App", "1", false) };
        store.ImportEvents([Event(Time, 1), Event(Time.AddDays(1), 2), change, Event(Time.AddDays(3), 4), Event(Time.AddDays(4), 5) with { Channel = "Other" }]);

        Assert.Equal([1, 3, 5], store.GetChangeHistory().Select(e => e.RecordId));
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
    public void DeletingARecordingLeavesTheOthersAlone()
    {
        var usage = new ProcessUsage("game", 1, 50, 1024, null);
        using var store = HistoryStore.Open(DatabasePath);
        var old = store.StartRecordingSession(Time.AddDays(-400), TimeSpan.FromSeconds(1));
        store.SaveSamples(old, [Sample(Time.AddDays(-400), cpu: 1)]);
        store.SaveProcessSamples(old, [new ProcessSample(Time.AddDays(-400), [usage])]);
        var kept = store.StartRecordingSession(Time, TimeSpan.FromSeconds(1));
        store.SaveSamples(kept, [Sample(Time, cpu: 2)]);
        store.SaveProcessSamples(kept, [new ProcessSample(Time, [usage])]);

        Assert.True(store.DeleteRecording(old));
        Assert.False(store.DeleteRecording(old));

        Assert.Equal(kept, Assert.Single(store.GetRecordingSessions()).Id);
        Assert.Equal(Time, Assert.Single(store.GetSamples(DateTimeOffset.MinValue, DateTimeOffset.MaxValue)).Timestamp);
        Assert.Single(store.GetProcessSamples(DateTimeOffset.MinValue, DateTimeOffset.MaxValue));
    }

    [Fact]
    public void ADeletedRecordingsNumberIsNeverUsedAgain()
    {
        long newest;
        using (var store = HistoryStore.Open(DatabasePath))
        {
            store.StartRecordingSession(Time, TimeSpan.FromSeconds(1));
            newest = store.StartRecordingSession(Time, TimeSpan.FromSeconds(1));
            store.DeleteRecording(newest);
        }

        using var reopened = HistoryStore.Open(DatabasePath);
        Assert.Equal(newest + 1, reopened.StartRecordingSession(Time, TimeSpan.FromSeconds(1)));
        reopened.DeleteAllRecordings();
        Assert.Equal(newest + 2, reopened.StartRecordingSession(Time, TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public void AHistoryFromBeforeSharedStorageKeepsEveryEventSampleAndScan()
    {
        DiagnosticEvent Event(long record, string? message, string value) =>
            new("p", "System", 17, Time.AddSeconds(record), EventSeverity.Warning, EventKind.HardwareError)
            {
                RecordId = record, Message = message, Data = new Dictionary<string, string> { ["a"] = value },
            };

        DiagnosticEvent[] events = [Event(1, "same", "x"), Event(2, "same", "x"), Event(3, null, "y")];
        using (var store = HistoryStore.Open(DatabasePath))
        {
            store.ImportEvents(events);
            store.StartRecordingSession(Time, TimeSpan.FromSeconds(1));
        }

        // Back to how version 8 stored them.
        using (var raw = new SqliteConnection($"Data Source={DatabasePath};Pooling=False"))
        {
            raw.Open();
            using var command = raw.CreateCommand();
            command.CommandText = """
                ALTER TABLE events ADD COLUMN message TEXT;
                ALTER TABLE events ADD COLUMN data_json TEXT NOT NULL DEFAULT '';
                UPDATE events SET message = (SELECT text FROM event_texts WHERE id = message_id), data_json = (SELECT text FROM event_texts WHERE id = data_id);
                ALTER TABLE events DROP COLUMN message_id;
                ALTER TABLE events DROP COLUMN data_id;
                DROP TABLE event_texts;
                DROP TABLE inventory_changes;
                DROP TABLE inventory_items;
                INSERT INTO inventory_snapshots VALUES (1, 638000000000000000, 0, $scan1), (2, 638000000000000001, 0, $scan2);
                INSERT INTO samples VALUES (1, 638000000000000000, 0, '{"cpu.total.utilization_percent":18.784685212373734}');
                PRAGMA user_version = 8;
                """;
            const string Scan = """{"takenAt":"2026-11-01T00:00:00+00:00","windowsVersion":"W","items":[{"category":"Driver","key":"gpu","name":"gpu","version":"1"}],"problems":[],"unreadable":[]}""";
            command.Parameters.AddWithValue("$scan1", Scan);
            command.Parameters.AddWithValue("$scan2", Scan.Replace("\"version\":\"1\"", "\"version\":\"2\"", StringComparison.Ordinal));
            command.ExecuteNonQuery();
        }

        using var upgraded = HistoryStore.Open(DatabasePath);
        Assert.Equal(events.Select(e => (e.RecordId, e.Message, e.Data["a"])), upgraded.GetEvents().Select(e => (e.RecordId, e.Message, e.Data["a"])));
        Assert.Equal(0, upgraded.ImportEvents(events));
        Assert.Equal(["1", "2"], new long[] { 1, 2 }.Select(id => Assert.Single(upgraded.LoadInventory(id)!.Items).Version));
        Assert.Equal(18.784685212373734, Assert.Single(upgraded.GetSamples(DateTimeOffset.MinValue, DateTimeOffset.MaxValue)).Values[MetricNames.CpuTotal]);
    }

    [Fact]
    public void ReimportingUpdatesInterpretedFieldsWithoutDuplicating()
    {
        using var store = HistoryStore.Open(DatabasePath);
        var original = Event(Time, recordId: 7);
        store.ImportEvents([original]);

        var test = new HardwareTestResult("Windows Memory Diagnostic", TestOutcome.Failed, 1, "12 passes, 1 bad page");
        Assert.Equal(0, store.ImportEvents([original with { Subject = "better subject", Test = test }]));

        var stored = Assert.Single(store.GetEvents());
        Assert.Equal("better subject", stored.Subject);
        Assert.Equal(test, stored.Test);
    }

    [Fact]
    public void IgnoreIsStoredAsADifferentKindOfResolution()
    {
        using var store = HistoryStore.Open(DatabasePath);
        store.SetResolution(new FindingResolution("event:x", Time, "noise") { Kind = ResolutionKind.Ignored });
        store.SetResolution(new FindingResolution("crash:y", Time, null));

        var resolutions = store.GetResolutions();
        Assert.Equal(ResolutionKind.Ignored, resolutions["event:x"].Kind);
        Assert.Equal(ResolutionKind.Resolved, resolutions["crash:y"].Kind);

        Assert.Equal(2, store.ClearResolutions());
        Assert.Empty(store.GetResolutions());
    }

    [Fact]
    public void SettingsCanBeReadAndReplaced()
    {
        using var store = HistoryStore.Open(DatabasePath);
        Assert.Null(store.GetSetting("event_catalog_version"));

        store.SetSetting("event_catalog_version", "a");
        store.SetSetting("event_catalog_version", "b");

        Assert.Equal("b", store.GetSetting("event_catalog_version"));
    }

    [Fact]
    public void DeleteDatabaseRemovesTheFileItsSideFilesAndTheEmptyFolder()
    {
        var folder = Path.Combine(_folder, "SystemTrace");
        var path = Path.Combine(folder, "history.db");
        using (var store = HistoryStore.Open(path))
        {
            store.AddNote(Time, "note");
        }

        var deleted = HistoryStore.DeleteDatabase(path);

        Assert.Contains(path, deleted);
        Assert.False(File.Exists(path));
        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public void DeleteDatabaseLeavesOtherFilesInTheFolderAlone()
    {
        var folder = Path.Combine(_folder, "Shared");
        var path = Path.Combine(folder, "history.db");
        using (HistoryStore.Open(path))
        {
        }

        File.WriteAllText(Path.Combine(folder, "other.txt"), "keep me");

        HistoryStore.DeleteDatabase(path);

        Assert.True(File.Exists(Path.Combine(folder, "other.txt")));
    }

    [Fact]
    public void InventoryScansRoundTripInOrder()
    {
        var item = new InventoryItem(InventoryCategory.Driver, "IOMap", "IOMap", "3.2.0.0", "ASUSTeK Computer Inc.", new DateOnly(2026, 8, 13), @"C:\WINDOWS\system32\drivers\IOMap64.sys", "Disabled", "Running");
        var first = new InventorySnapshot(Time, "Windows 11 Home 26H2", [item], []);
        var second = first with { TakenAt = Time.AddDays(1), Unreadable = [InventoryCategory.WindowsUpdate] };

        using var store = HistoryStore.Open(DatabasePath);
        store.SaveInventory(second);
        var saved = store.SaveInventory(first);

        var entries = store.GetInventories();
        Assert.Equal([Time, Time.AddDays(1)], entries.Select(e => e.TakenAt));
        var loaded = store.LoadInventory(saved.Id)!;
        Assert.Equal(item, Assert.Single(loaded.Items));
        Assert.Equal([InventoryCategory.WindowsUpdate], store.LoadInventory(entries[1].Id)!.Unreadable);
    }

    [Fact]
    public void OnlyChangedItemsAreStoredAgainAndEveryScanStaysExact()
    {
        static InventoryItem Item(InventoryCategory category, string name, string version, string state = "Running") =>
            new(category, name, name, version, null, null, null, "Auto", state);

        InventoryItem same = Item(InventoryCategory.Driver, "same", "1"), old = Item(InventoryCategory.Driver, "gpu", "1"), program = Item(InventoryCategory.Program, "app", "5");
        InventoryItem[][] scans =
        [
            [same, old, program],
            [same, old with { Version = "2" }, program with { State = "Stopped" }],
            [same, old with { Version = "3" }],
            [same, old with { Version = "3" }, program, Item(InventoryCategory.Service, "new", "1")],
        ];

        using var store = HistoryStore.Open(DatabasePath);
        var ids = scans.Select((items, i) => store.SaveInventory(new InventorySnapshot(Time.AddDays(i), null, items, [])).Id).ToList();
        var failed = store.SaveInventory(new InventorySnapshot(Time.AddDays(9), null, [same], ["x"]) { Unreadable = [InventoryCategory.Program, InventoryCategory.Service] }).Id;

        for (var i = 0; i < scans.Length; i++)
        {
            Assert.Equal(scans[i].OrderBy(x => x.Key), store.LoadInventory(ids[i])!.Items.OrderBy(x => x.Key));
        }

        Assert.Equal([same], store.LoadInventory(failed)!.Items);
        Assert.Equal((0, 1, 2), (store.GetUpdateCounts(ids[0])(old), store.GetUpdateCounts(ids[1])(old), store.GetUpdateCounts(ids[3])(old)));
        Assert.Equal(0, store.GetUpdateCounts(ids[3])(program)); // Stopped, uninstalled and back: none of that is an update.

        using var raw = new SqliteConnection($"Data Source={DatabasePath};Pooling=False");
        raw.Open();
        using var command = raw.CreateCommand();
        command.CommandText = "SELECT (SELECT COUNT(*) FROM inventory_items) * 100 + (SELECT COUNT(*) FROM inventory_changes)";
        Assert.Equal(406L, command.ExecuteScalar()); // 4 items once each, and 6 changes: gpu twice and gone, app stopped, gone and back.
    }

    [Fact]
    public void DeletedEventsLeaveNothingBehindAndTheTimeBecomesUnknown()
    {
        DiagnosticEvent Event(long record, DateTimeOffset at, string message) =>
            new("p", "System", 1, at, EventSeverity.Error, EventKind.ServiceFailure) { RecordId = record, Message = message };

        using var store = HistoryStore.Open(DatabasePath);
        store.ImportEvents([Event(1, Time.AddDays(-400), "old"), Event(2, Time, "new")]);
        store.ExtendLogCoverage("System", Time.AddDays(-500), Time, null);
        var cutoff = Time.AddDays(-365);
        Assert.Equal(1, store.CountEvents(cutoff));

        store.DeleteEvents(cutoff);

        Assert.Equal("new", Assert.Single(store.GetEvents()).Message);
        Assert.Equal(cutoff, Assert.Single(store.GetLogCoverage()).From);
        Assert.Equal(cutoff, store.EventsKeptFrom);
    }

    [Fact]
    public void ProcessSamplesRoundTrip()
    {
        var usage = new ProcessUsage("llama-server", 2, 4.5, 800L * 1024 * 1024, 12_000) { GpuPercent = 95, GpuDedicatedBytes = 7L * 1024 * 1024 * 1024 };

        using var store = HistoryStore.Open(DatabasePath);
        var session = store.StartRecordingSession(Time, TimeSpan.FromSeconds(1));
        store.SaveProcessSamples(session, [new ProcessSample(Time, [usage]), new ProcessSample(Time.AddHours(30), [usage])]);

        var loaded = store.GetProcessSamples(Time, Time.AddHours(31));
        Assert.Equal(2, loaded.Count);
        Assert.Equal(usage, loaded[0].Processes[0]);
    }

    [Fact]
    public void DumpAnalysisRoundTripsAndReanalysisReplacesIt()
    {
        var header = new DumpHeaderInfo(15, 26300, "x64", 20, new BugCheck(0x7E, 0xFFFFFFFFC0000005, 0xFFFFF8063D6A9B29, 0, 0), 4, Time, ["ntoskrnl.exe", "nvlddmkm.sys"]);
        var first = new DumpAnalysis("112426-11703-01.dmp", @"C:\WINDOWS\Minidump\112426-11703-01.dmp", 5924570, Time, Time.AddDays(1))
        {
            Header = header,
            DebuggerError = "No Windows debugger is available.",
        };
        var second = first with
        {
            AnalyzedAt = Time.AddDays(2),
            DebuggerError = null,
            Debugger = new DebuggerFindings("nvlddmkm", "nvlddmkm.sys", null, "nvlddmkm+1a2b3c", "System", "AV_nvlddmkm!unknown_function", ["nt!KeBugCheckEx"], false),
            DebuggerVersion = "1.2611.4001.0",
        };

        using var store = HistoryStore.Open(DatabasePath);
        store.SaveDumpAnalysis(first, null);
        store.SaveDumpAnalysis(second, "full debugger output");

        var loaded = Assert.Single(store.GetDumpAnalyses());
        Assert.Equal(header.BugCheck, loaded.Header!.BugCheck);
        Assert.Equal(header.LoadedDrivers, loaded.Header.LoadedDrivers);
        Assert.Equal("nvlddmkm.sys", loaded.Debugger!.ImageName);
        Assert.Equal(["nt!KeBugCheckEx"], loaded.Debugger.Stack);
        Assert.Null(loaded.DebuggerError);
        Assert.Equal("full debugger output", store.GetDebuggerOutput("112426-11703-01.dmp"));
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

/// <summary>First launch: several parts of the app open the same brand-new database at once.</summary>
public sealed class HistoryStoreFirstOpenTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("systemtrace-first-open-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public async Task OpeningANewDatabaseFromSeveralThreadsAtOnceSetsItUpOnce()
    {
        for (var round = 0; round < 30; round++)
        {
            var path = Path.Combine(_folder, $"history-{round}.db");
            using var start = new Barrier(4);
            await Task.WhenAll(Enumerable.Range(0, 4).Select(i => Task.Factory.StartNew(
                () =>
                {
                    start.SignalAndWait();

                    // Slightly different starts each round, so some threads arrive while another is partway through.
                    var arrive = Stopwatch.StartNew();
                    SpinWait.SpinUntil(() => arrive.Elapsed.TotalMilliseconds >= i * round * 0.25);
                    using var store = HistoryStore.Open(path);
                    store.AddNote(DateTimeOffset.Now, $"note {i}");
                },
                CancellationToken.None,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default)));

            using var check = HistoryStore.Open(path);
            Assert.Equal(4, check.GetNotes().Count);
        }
    }

    /// <summary>An empty folder left behind is harmless, so it must not make deleting the history look failed.</summary>
    [Fact]
    public void AFolderThatCantBeRemovedDoesntStopDeletingTheHistory()
    {
        var parent = Directory.CreateTempSubdirectory("systemtrace-folder-");
        var folder = parent.CreateSubdirectory("data");
        var path = Path.Combine(folder.FullName, "history.db");
        HistoryStore.Open(path).Dispose();
        var before = Environment.CurrentDirectory;
        try
        {
            if (OperatingSystem.IsWindows())
            {
                Environment.CurrentDirectory = folder.FullName; // Windows keeps a folder that a program is in.
            }
            else
            {
                File.SetUnixFileMode(parent.FullName, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            }

            Assert.Equal([path], HistoryStore.DeleteDatabase(path));
            Assert.False(File.Exists(path));
            Assert.True(Directory.Exists(folder.FullName)); // Otherwise this test proves nothing.
        }
        finally
        {
            Environment.CurrentDirectory = before;
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(parent.FullName, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }

            parent.Delete(recursive: true);
        }
    }
}
