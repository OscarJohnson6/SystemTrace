using SystemTrace.Core.Interfaces;
using SystemTrace.Core.Models;
using SystemTrace.Storage;

namespace SystemTrace.Services;

public static class HistorySync
{
    // Records can be written slightly out of order (the bugcheck report arrives minutes after boot),
    // so resume a little before the newest stored event; already stored events are ignored on import.
    private static readonly TimeSpan Overlap = TimeSpan.FromHours(1);

    /// <summary>
    /// Copies new events from the system logs into the history. The first run collects everything
    /// the logs still hold; later runs only collect what is new. Events already rotated out of the
    /// Windows logs stay available from the history.
    /// </summary>
    public static async Task<(int Added, IReadOnlyList<EventSourceResult> Sources)> SyncAsync(
        HistoryStore store, IEventLogProvider provider, CancellationToken cancellationToken)
    {
        var from = store.GetLatestEventTime() - Overlap;
        var collection = await provider.CollectAsync(from, cancellationToken);
        return (store.ImportEvents(collection.Events), collection.Sources);
    }
}
