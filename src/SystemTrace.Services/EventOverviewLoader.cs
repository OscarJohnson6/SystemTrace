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
}

public static class EventOverviewLoader
{
    /// <summary>
    /// Syncs new events into the history, then analyzes the history for the window. The CLI and
    /// the GUI both go through here, so they always show the same findings.
    /// </summary>
    /// <returns>Null where event collection is not implemented for this platform.</returns>
    /// <param name="until">End of the window for a custom range; null means up to now.</param>
    public static async Task<EventOverview?> LoadAsync(
        HistoryStore store, DateTimeOffset? since, DateTimeOffset? until = null, CancellationToken cancellationToken = default)
    {
        if (PlatformServices.CreateEventLogProvider() is not { } provider)
        {
            return null;
        }

        var (_, sources) = await HistorySync.SyncAsync(store, provider, cancellationToken);

        // Analyze the history, not just what the logs still hold: older events survive log rotation there.
        var events = store.GetEvents(since);
        if (until is { } end)
        {
            events = events.Where(e => e.Timestamp <= end).ToList();
        }
        var analysis = EventAnalyzer.Analyze(events);
        var findings = FindingReview.Review(analysis, events, store.GetResolutions());
        return new EventOverview(since, sources, events, analysis, findings) { Until = until };
    }
}
