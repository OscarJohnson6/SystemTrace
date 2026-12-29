using SystemTrace.Core.Analysis;
using SystemTrace.Core.Models;
using SystemTrace.Storage;

namespace SystemTrace.Services;

/// <summary>Everything a front end shows about events for one time window.</summary>
/// <param name="Sources">What this sync read from each system log.</param>
public sealed record EventOverview(
    DateTimeOffset? Since,
    IReadOnlyList<EventSourceResult> Sources,
    IReadOnlyList<DiagnosticEvent> Events,
    EventAnalysis Analysis,
    IReadOnlyList<Finding> Findings)
{
    /// <summary>End of the window; null means up to now.</summary>
    public DateTimeOffset? Until { get; init; }

    /// <summary>Updates, drivers, services and programs installed or removed in the window, grouped.</summary>
    public IReadOnlyList<ChangeGroup> Changes { get; init; } = [];

    /// <summary>The same, starting a week earlier: what was new just before the window's first crash matters too.</summary>
    public IReadOnlyList<ChangeGroup> ChangesWithLead { get; init; } = [];

    /// <summary>The oldest event ever stored, so "nothing was installed before it" and "not known" stay different.</summary>
    public DateTimeOffset? HistoryStart { get; init; }

    /// <summary>The periods each log was collected for. Outside them, "no crashes" means "not known".</summary>
    public IReadOnlyList<LogCoverage> Coverage { get; init; } = [];
}

public static class EventOverviewLoader
{
    /// <summary>Only copies new events into the history. Much cheaper than loading, and often there is nothing new.</summary>
    /// <returns>How many were added, and what was read; null where event collection isn't implemented.</returns>
    public static async Task<(int Added, IReadOnlyList<EventSourceResult> Sources)?> SyncAsync(HistoryStore store, CancellationToken cancellationToken = default) =>
        PlatformServices.CreateEventLogProvider() is { } provider
            ? await HistorySync.SyncAsync(store, provider, cancellationToken)
            : null;

    /// <summary>
    /// Syncs new events into the history, then analyzes the history for the window. The CLI and
    /// the GUI both go through here, so they always show the same findings.
    /// </summary>
    /// <returns>Null where event collection is not implemented for this platform.</returns>
    /// <param name="until">End of the window for a custom range; null means up to now.</param>
    public static async Task<EventOverview?> LoadAsync(
        HistoryStore store, DateTimeOffset? since, DateTimeOffset? until = null, CancellationToken cancellationToken = default) =>
        await SyncAsync(store, cancellationToken) is var (_, sources) ? Load(store, sources, since, until) : null;

    /// <summary>Analyzes the history as it is, right after a sync that already read the logs.</summary>
    public static EventOverview Load(HistoryStore store, IReadOnlyList<EventSourceResult> sources, DateTimeOffset? since, DateTimeOffset? until)
    {
        // Analyze the history, not just what the logs still hold: older events survive log rotation there.
        var events = store.GetEvents(since);
        if (until is { } end)
        {
            events = events.Where(e => e.Timestamp <= end).ToList();
        }
        var analysis = EventAnalyzer.Analyze(events);
        var findings = FindingReview.Review(analysis, events, store.GetResolutions());
        // Changes look at all of history, so a driver installed long ago and reinstalled now isn't mistaken for new.
        var history = store.GetChangeHistory();
        return new EventOverview(since, sources, events, analysis, findings)
        {
            Until = until,
            Changes = ChangeTimeline.Build(history, since, until),
            ChangesWithLead = ChangeTimeline.Build(history, since - ProblemBuilder.LeadTime, until),
            HistoryStart = history.Count == 0 ? null : history.Min(e => e.Timestamp),
            Coverage = store.GetLogCoverage(),
        };
    }
}
