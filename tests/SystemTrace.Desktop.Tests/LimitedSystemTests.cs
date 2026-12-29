using SystemTrace.Core.Interfaces;
using SystemTrace.Core.Models;
using SystemTrace.Desktop.ViewModels;
using SystemTrace.Services;
using SystemTrace.Storage;

[assembly: CollectionBehavior(DisableTestParallelization = true)] // These tests replace the system for the whole process.

namespace SystemTrace.Desktop.Tests;

/// <summary>The window on a system without a deep scan or crash dumps, as Linux is for now: it offers neither.</summary>
public sealed class LimitedSystemTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("systemtrace-limited-").FullName;

    private string DatabasePath => Path.Combine(_folder, "history.db");

    public LimitedSystemTests() => PlatformServices.Replacement = new LimitedSystem();

    public void Dispose()
    {
        PlatformServices.Replacement = null;
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public Task WhatTheSystemCantDoIsNotOffered() => UiThread.RunAsync(async () =>
    {
        using (var store = HistoryStore.Open(DatabasePath))
        {
            store.SetSetting("ui.tab", nameof(AppTab.System)); // Saved on another system, or by an older version.
        }

        using var app = new DashboardViewModel(DatabasePath);
        await app.RefreshCommand.ExecuteAsync(null);

        Assert.StartsWith("Updated", app.Status, StringComparison.Ordinal);
        Assert.False(app.OffersDeepScan);
        Assert.False(app.OffersDumpAnalysis);
        Assert.False(app.SystemTab.RunScanCommand.CanExecute(null));
        Assert.Equal(AppTab.Dashboard, app.CurrentTab);
        Assert.Equal(["All", "Programs"], app.InstallFilters.Select(f => f.Label));
        Assert.DoesNotContain("deep scan", app.InstallsHint + app.VerdictDetail, StringComparison.OrdinalIgnoreCase);
    });

    [Fact]
    public Task AHistoryThatCantBeSavedToIsStillShown() => UiThread.RunAsync(async () =>
    {
        using (var store = HistoryStore.Open(DatabasePath))
        {
            store.AddNote(DateTimeOffset.Now, "from before");
        }

        File.SetAttributes(DatabasePath, FileAttributes.ReadOnly);
        try
        {
            using var app = new DashboardViewModel(DatabasePath);
            await app.RefreshCommand.ExecuteAsync(null);

            Assert.StartsWith("Updated", app.Status, StringComparison.Ordinal);
            Assert.Single(app.Notes);
            Assert.Contains("Nothing can be saved", app.NotSavedNotice, StringComparison.Ordinal);

            File.SetAttributes(DatabasePath, FileAttributes.Normal);
            await app.RefreshCommand.ExecuteAsync(null);
            Assert.Null(app.NotSavedNotice);
        }
        finally
        {
            File.SetAttributes(DatabasePath, FileAttributes.Normal);
        }
    });

    [Fact]
    public Task AllHistoryIsNeverShorterThanAnotherPeriod() => UiThread.RunAsync(async () =>
    {
        using var app = new DashboardViewModel(DatabasePath);
        await app.RefreshCommand.ExecuteAsync(null);
        var month = app.TimelineColumns;
        app.SelectedWindow = app.WindowOptions.Single(o => o.Since == "all");
        await UiThread.UntilAsync(() => app.TimelineTitle.Contains("all saved history", StringComparison.Ordinal), "all history being shown");

        // Nothing went wrong in those three days, but they were recorded: "no records", then four days.
        Assert.Equal(5, app.TimelineColumns.Count);
        Assert.Equal(month.Count, app.TimelineColumns.Count);
        Assert.True(app.TimelineColumns[0].NoRecords);
        Assert.Contains("didn't go back further", app.TimelineColumns[0].Tooltip, StringComparison.Ordinal);
        Assert.Equal(app.TimelineColumns[0].Tooltip, month[0].Tooltip);
    });

    private sealed class LimitedSystem : IPlatform, ISystemInfoProvider, IConfigurationProvider, IEventLogProvider
    {
        public string Name => "Limited";
        public string CatalogVersion => "limited";
        public ISystemInfoProvider SystemInfo => this;
        public IConfigurationProvider Configuration => this;
        public IEventLogProvider Events => this;
        public IInventoryProvider? Inventory => null;
        public ICrashDumps? CrashDumps => null;
        public IReadOnlyList<ChangeType> LoggedChanges => [ChangeType.ProgramInstalled];
        public string? LoggedChangesNote => null;
        public (string Folder, string ShortName) UserFolder => (string.Empty, "~");
        public IMetricSource? CreateMetricSource() => null;
        public IProcessSource? CreateProcessSource() => null;
        public IDisposable? WatchEvents(Action onEvent) => null;
        public string? StorageRedirectionNotice(string databasePath) => null;

        public void StopTaskbarFlash(nint window)
        {
        }

        public Task<SystemInfo> GetSystemInfoAsync(CancellationToken cancellationToken = default) => Task.FromResult(new SystemInfo(
            "sample", null, new OperatingSystemInfo("Limited", null, null, "1", "X64"), new CpuInfo(null, 4), new MemoryInfo(null), DateTimeOffset.Now));

        public async Task<ConfigurationSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default) =>
            new(await GetSystemInfoAsync(cancellationToken), null, [], []);

        public Task<EventCollectionResult> CollectAsync(DateTimeOffset? since, CancellationToken cancellationToken = default) =>
            Task.FromResult(new EventCollectionResult(since, [], [new EventSourceResult("System", EventSourceStatus.Read, 0, null) { OldestRecord = DateTimeOffset.Now.AddDays(-3) }]));
    }
}
