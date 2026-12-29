using SystemTrace.Core.Interfaces;
using SystemTrace.Core.Models;
using SystemTrace.Storage;

namespace SystemTrace.Services.Tests;

public sealed class HistorySyncTests : IDisposable
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Now;

    private readonly string _folder = Directory.CreateTempSubdirectory("systemtrace-sync-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public async Task ALogStillReachingBackToTheLastVisitLeavesNoGap()
    {
        using var store = Open();
        await Sync(store, oldest: Now.AddDays(-100));
        await Sync(store, oldest: Now.AddDays(-90)); // Windows overwrote ten days, but those were already collected.

        var covered = Assert.Single(store.GetLogCoverage());
        Assert.Equal(Now.AddDays(-100), covered.From);
        Assert.True(covered.To >= Now);
    }

    [Fact]
    public async Task RecordsOverwrittenSinceTheLastVisitAreAGap()
    {
        using var store = Open();
        store.ExtendLogCoverage(LogCoverage.CrashLog, Now.AddYears(-6), Now.AddYears(-5), null);

        await Sync(store, oldest: Now.AddDays(-90));

        Assert.Equal([Now.AddYears(-6), Now.AddDays(-90)], store.GetLogCoverage().Select(c => c.From));
        Assert.Equal(Now.AddYears(-5), store.GetLogCoverage()[0].To);
    }

    [Fact]
    public async Task AHistoryFromAnOlderVersionStartsAtItsOldestEvent()
    {
        using var store = Open();
        store.ImportEvents([Event(Now.AddDays(-200))]);

        await Sync(store, oldest: Now.AddDays(-90));

        Assert.Equal(Now.AddDays(-200), Assert.Single(store.GetLogCoverage()).From);
    }

    [Fact]
    public async Task EventsTheUserDeletedAreNotCollectedAgain()
    {
        using var store = Open();
        store.ImportEvents([Event(Now.AddDays(-200))]);
        store.DeleteEvents(Now.AddDays(-90));

        var provider = new FakeProvider(new EventSourceResult(LogCoverage.CrashLog, EventSourceStatus.Read, 0, null) { OldestRecord = Now.AddDays(-300) });
        await HistorySync.SyncAsync(store, provider, default);

        Assert.Equal(Now.AddDays(-90), provider.AskedSince);
        Assert.Equal(Now.AddDays(-90), Assert.Single(store.GetLogCoverage()).From);
    }

    [Fact]
    public async Task ALogThatCouldNotBeReadIsNotCountedAsCovered()
    {
        using var store = Open();
        await HistorySync.SyncAsync(store, new FakeProvider(new EventSourceResult(LogCoverage.CrashLog, EventSourceStatus.Failed, 0, "x") { OldestRecord = Now }), default);
        await Sync(store, oldest: null); // An empty log says nothing about any period either.

        Assert.Empty(store.GetLogCoverage());
    }

    [Fact]
    public async Task EverythingIsCollectedAgainUntilAllLogsWereRead()
    {
        using var store = Open();
        store.ImportEvents([Event(Now.AddDays(-1))]);
        var failing = new FakeProvider(new EventSourceResult(LogCoverage.CrashLog, EventSourceStatus.AccessDenied, 0, "x"));
        await HistorySync.SyncAsync(store, failing, default);

        // The next try must ask for everything again, not only for what's new since then.
        var working = new FakeProvider(new EventSourceResult(LogCoverage.CrashLog, EventSourceStatus.Read, 0, null));
        await HistorySync.SyncAsync(store, working, default);
        Assert.Null(working.AskedSince);

        await HistorySync.SyncAsync(store, working, default);
        Assert.NotNull(working.AskedSince);
    }

    private HistoryStore Open() => HistoryStore.Open(Path.Combine(_folder, "history.db"));

    private static Task<(int Added, IReadOnlyList<EventSourceResult> Sources)> Sync(HistoryStore store, DateTimeOffset? oldest) =>
        HistorySync.SyncAsync(store, new FakeProvider(new EventSourceResult(LogCoverage.CrashLog, EventSourceStatus.Read, 0, null) { OldestRecord = oldest }), default);

    private static DiagnosticEvent Event(DateTimeOffset at) =>
        new("EventLog", LogCoverage.CrashLog, 6008, at, EventSeverity.Error, EventKind.UnexpectedShutdown) { RecordId = 1 };

    private sealed class FakeProvider(EventSourceResult source) : IEventLogProvider
    {
        public string CatalogVersion => "1";

        public DateTimeOffset? AskedSince { get; private set; }

        public Task<EventCollectionResult> CollectAsync(DateTimeOffset? since, CancellationToken cancellationToken = default)
        {
            AskedSince = since;
            return Task.FromResult(new EventCollectionResult(since, [], [source]));
        }
    }
}
