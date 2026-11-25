using SystemTrace.Core.Analysis;
using SystemTrace.Storage;

namespace SystemTrace.Cli;

internal static class EventsCommand
{
    public static async Task<int> RunAsync(DateTimeOffset? since, bool json, bool showResolved, string? historyPath, CancellationToken cancellationToken)
    {
        if (PlatformServices.CreateEventLogProvider() is not { } provider)
        {
            await Console.Error.WriteLineAsync("Event collection is not implemented on this platform yet.");
            return 1;
        }

        using var store = HistoryStore.Open(historyPath ?? HistoryStore.DefaultPath);
        var (_, sources) = await HistorySync.SyncAsync(store, provider, cancellationToken);

        // Analyze the history, not just what the logs still hold: older events survive log rotation there.
        var events = store.GetEvents(since);
        var analysis = EventAnalyzer.Analyze(events);
        var findings = FindingReview.Review(analysis, events, store.GetResolutions());

        if (json)
        {
            JsonOutput.Write(Console.Out, new { since, sources, analysis, findings });
        }
        else
        {
            EventsOutput.WriteText(Console.Out, since, sources, analysis, findings, showResolved);
        }

        return 0;
    }
}
