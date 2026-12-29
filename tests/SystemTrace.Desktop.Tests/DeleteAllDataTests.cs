using SystemTrace.Core.Interfaces;
using SystemTrace.Core.Models;
using SystemTrace.Desktop.ViewModels;
using SystemTrace.Services;
using SystemTrace.Storage;

namespace SystemTrace.Desktop.Tests;

/// <summary>"Close and delete all data" while a recording and a deep scan are still working on the history.</summary>
public sealed class DeleteAllDataTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("systemtrace-delete-").FullName;
    private readonly BusySystem _system = new();

    private string DatabasePath => Path.Combine(_folder, "data", "history.db");

    public DeleteAllDataTests() => PlatformServices.Replacement = _system;

    public void Dispose()
    {
        PlatformServices.Replacement = null;
        _system.Dispose();
        for (var attempt = 1; Directory.Exists(_folder); attempt++)
        {
            try
            {
                Directory.Delete(_folder, recursive: true);
            }
            catch (IOException) when (attempt < 50)
            {
                Thread.Sleep(100); // The window's last reads end by themselves.
            }
        }
    }

    [Fact]
    public Task NothingComesBackWhenDeletedDuringARecordingAndAScan() => UiThread.RunAsync(async () =>
    {
        using var app = await OpenAsync();
        app.Recordings.StartRecordingCommand.Execute(null);
        await UiThread.UntilAsync(() => app.Recordings.RecordingStatus.Contains("samples over", StringComparison.Ordinal), "a recording");
        var scan = app.SystemTab.RunScanCommand.ExecuteAsync(null);
        await UiThread.UntilAsync(() => _system.IsReading, "the scan reading");

        await DeleteAndCloseAsync(app);
        _system.Finish.Set(); // The scan's last step, had it not been stopped: saving to the history.
        await scan;

        Assert.False(File.Exists(DatabasePath));
        Assert.False(Directory.Exists(Path.GetDirectoryName(DatabasePath)));
    });

    [Fact]
    public Task ItWaitsForAnAnalysisThatHasTheHistoryOpen() => UiThread.RunAsync(async () =>
    {
        _system.HoldDumps = true;
        using var app = await OpenAsync();
        _system.Finish.Set();
        _ = app.SystemTab.RunScanCommand.ExecuteAsync(null);
        await UiThread.UntilAsync(() => _system.IsCopying, "the dumps being copied");

        await DeleteAndCloseAsync(app);

        Assert.False(File.Exists(DatabasePath));
    });

    [Fact]
    public Task NothingIsDeletedWhenSomethingCantBeStopped() => UiThread.RunAsync(async () =>
    {
        (_system.HoldDumps, _system.IgnoresStop) = (true, true);
        using var app = await OpenAsync();
        app.StopTimeout = TimeSpan.FromMilliseconds(300);
        app.ShutdownRequested += (_, _) => Assert.Fail("It closed although nothing was deleted.");
        var scan = app.SystemTab.RunScanCommand.ExecuteAsync(null);
        await UiThread.UntilAsync(() => _system.IsCopying, "the dumps being copied");

        await app.DeleteAllDataCommand.ExecuteAsync(null);

        Assert.StartsWith("Nothing was deleted", app.Status, StringComparison.Ordinal);
        Assert.True(File.Exists(DatabasePath));
        _system.Answer.SetResult();
        await scan;
    });

    [Fact]
    public Task ASecondSystemTraceKeepsEverythingOnWindows() => UiThread.RunAsync(async () =>
    {
        using var app = await OpenAsync();
        using (HistoryStore.Open(DatabasePath))
        {
            await app.DeleteAllDataCommand.ExecuteAsync(null);

            // Linux deletes open files, so there nothing is in the way.
            Assert.Equal(OperatingSystem.IsWindows(), File.Exists(DatabasePath));
            Assert.Equal(OperatingSystem.IsWindows(), app.Status.Contains("open a second time", StringComparison.Ordinal));
            Assert.NotEqual(OperatingSystem.IsWindows(), app.DeleteDataOnExit);
        }
    });

    private async Task<DashboardViewModel> OpenAsync()
    {
        var app = new DashboardViewModel(DatabasePath);
        await app.RefreshCommand.ExecuteAsync(null);
        Assert.StartsWith("Updated", app.Status, StringComparison.Ordinal);
        return app;
    }

    // What App does when the ViewModel asks to close.
    private static async Task DeleteAndCloseAsync(DashboardViewModel app)
    {
        var closed = false;
        app.ShutdownRequested += (_, _) =>
        {
            app.Dispose();
            app.DeleteDataIfRequested();
            closed = true;
        };
        await app.DeleteAllDataCommand.ExecuteAsync(null);
        Assert.True(closed, app.Status);
    }

    private sealed class BusySystem : IPlatform, ISystemInfoProvider, IConfigurationProvider, IEventLogProvider, IInventoryProvider, ICrashDumps, IMetricSource, IDisposable
    {
        /// <summary>The scan reads until this is set or it's told to stop.</summary>
        public ManualResetEventSlim Finish { get; } = new();

        public bool HoldDumps { get; set; }

        /// <summary>As with an administrator prompt nobody answers.</summary>
        public bool IgnoresStop { get; set; }

        public TaskCompletionSource Answer { get; } = new();

        public volatile bool IsReading;
        public volatile bool IsCopying;

        public string Name => "Busy";
        public string CatalogVersion => "busy";
        public ISystemInfoProvider SystemInfo => this;
        public IConfigurationProvider Configuration => this;
        public IEventLogProvider Events => this;
        public IInventoryProvider Inventory => this;
        public ICrashDumps? CrashDumps => HoldDumps ? this : null;
        public IReadOnlyList<ChangeType> LoggedChanges => [];
        public string? LoggedChangesNote => null;
        public (string Folder, string ShortName) UserFolder => (string.Empty, "~");
        public bool MarksMicrosoftParts => false;
        public string Folder => "nowhere";
        public string InstallDebuggerCommand => "none";

        public IMetricSource CreateMetricSource() => this;
        public IProcessSource? CreateProcessSource() => null;
        public IDisposable? WatchEvents(Action onEvent) => null;
        public string? StorageRedirectionNotice(string databasePath) => null;
        public IReadOnlyDictionary<string, double> Sample() => new Dictionary<string, double> { [MetricNames.CpuTotal] = 1 };

        public void StopTaskbarFlash(nint window)
        {
        }

        public void Dispose()
        {
        }

        public InventorySnapshot Collect(string? systemVersion, IProgress<InventoryProgress>? progress, CancellationToken cancellationToken)
        {
            IsReading = true;
            Finish.Wait(cancellationToken);
            return new InventorySnapshot(DateTimeOffset.Now, systemVersion, [], []);
        }

        public IReadOnlyList<DumpFile> List() => [];
        public IReadOnlyList<string> NotYetCopied(string destination) => ["new.dmp"];

        public async Task<string?> CopyAsync(string destination, CancellationToken cancellationToken)
        {
            IsCopying = true;
            await Answer.Task.WaitAsync(IgnoresStop ? CancellationToken.None : cancellationToken);
            return null;
        }

        public bool TryRunCopyHelper(string[] args, out int exitCode)
        {
            exitCode = 0;
            return false;
        }

        public DebuggerAvailability FindDebugger(string debuggerFolder) => new(null, null, null, 0);
        public DebuggerLocation CopyDebuggerEngine(string packageFolder, string version, string debuggerFolder) => throw new NotSupportedException();
        public Task<DebuggerInstallOutcome> InstallDebuggerAsync(string debuggerFolder, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<string> AnalyzeAsync(DebuggerLocation debugger, string dumpPath, string symbolCache, bool useSymbolServer, TimeSpan timeout, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<SystemInfo> GetSystemInfoAsync(CancellationToken cancellationToken = default) => Task.FromResult(new SystemInfo(
            "sample", null, new OperatingSystemInfo("Busy", null, null, "1", "X64"), new CpuInfo(null, 4), new MemoryInfo(null), DateTimeOffset.Now));

        public async Task<ConfigurationSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default) =>
            new(await GetSystemInfoAsync(cancellationToken), null, [], []);

        public Task<EventCollectionResult> CollectAsync(DateTimeOffset? since, CancellationToken cancellationToken = default) =>
            Task.FromResult(new EventCollectionResult(since, [], [new EventSourceResult("System", EventSourceStatus.Read, 0, null)]));
    }
}
