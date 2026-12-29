using SystemTrace.Core.Interfaces;
using SystemTrace.Core.Models;
using SystemTrace.Storage;

namespace SystemTrace.Services;

public static class HistorySync
{
    public const string CatalogVersionSetting = "event_catalog_version";

    // Records can be written slightly out of order (the bugcheck report arrives minutes after boot),
    // so resume a little before the newest stored event; already stored events are ignored on import.
    private static readonly TimeSpan Overlap = TimeSpan.FromHours(1);

    /// <summary>
    /// Copies new events from the system logs into the history. The first run collects everything
    /// the logs still hold; later runs only collect what is new. Events already rotated out of the
    /// Windows logs stay available from the history.
    /// </summary>
    /// <remarks>
    /// If the event catalog changed since the history was last collected (a new event type, or better
    /// parsing), everything is collected again once. Otherwise an event type added later would only
    /// be collected from then on, missing what the logs already hold, such as an earlier memory test.
    /// </remarks>
    public static async Task<(int Added, IReadOnlyList<EventSourceResult> Sources)> SyncAsync(
        HistoryStore store, IEventLogProvider provider, CancellationToken cancellationToken)
    {
        var catalogChanged = store.GetSetting(CatalogVersionSetting) != provider.CatalogVersion;
        var from = catalogChanged ? null : store.GetLatestEventTime() - Overlap;
        if (store.EventsKeptFrom is { } keptFrom && (from is null || from < keptFrom))
        {
            from = keptFrom; // The user deleted what's older; the Windows logs may still have it.
        }

        var collectedAt = DateTimeOffset.Now;
        var lastImport = store.GetLastImportTime();
        var collection = await provider.CollectAsync(from, cancellationToken);
        var added = store.ImportEvents(collection.Events);
        foreach (var source in collection.Sources)
        {
            if (source is { Status: EventSourceStatus.Read, OldestRecord: { } oldest })
            {
                store.ExtendLogCoverage(source.Source, oldest < from && from == store.EventsKeptFrom ? from.Value : oldest, collectedAt, lastImport);
            }
        }

        // Only recorded once every log was read, so a failed read is retried in full next time.
        if (catalogChanged && collection.Sources.All(s => s.Status is EventSourceStatus.Read or EventSourceStatus.NotFound))
        {
            store.SetSetting(CatalogVersionSetting, provider.CatalogVersion);
        }

        return (added, collection.Sources);
    }
}
