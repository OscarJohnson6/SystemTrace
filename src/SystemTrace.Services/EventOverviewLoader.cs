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
    IReadOnlyList<Finding> Findings);

public static class EventOverviewLoader
{
    /// <summary>
    /// Syncs new events into the history, then analyzes the history for the window. The CLI and
    /// the GUI both go through here, so they always show the same findings.
    /// </summary>
    /// <returns>Null where event collection is not implemented for this platform.</returns>
    public static async Task<EventOverview?> LoadAsync(HistoryStore store, DateTimeOffset? since, CancellationToken cancellationToken = default)
    {
        if (PlatformServices.CreateEventLogProvider() is not { } provider)
        {
            return null;
        }

        var (_, sources) = await HistorySync.SyncAsync(store, provider, cancellationToken);

        // Analyze the history, not just what the logs still hold: older events survive log rotation there.
        var events = store.GetEvents(since);
        var analysis = EventAnalyzer.Analyze(events);
        var findings = FindingReview.Review(analysis, events, store.GetResolutions());
        return new EventOverview(since, sources, events, analysis, findings);
    }
}
