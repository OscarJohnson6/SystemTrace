using SystemTrace.Services;
using SystemTrace.Storage;

namespace SystemTrace.Cli;

internal static class EventsCommand
{
    public static async Task<int> RunAsync(DateTimeOffset? since, bool json, bool showResolved, string? historyPath, CancellationToken cancellationToken)
    {
        using var store = HistoryStore.Open(historyPath ?? HistoryStore.DefaultPath);
        if (await EventOverviewLoader.LoadAsync(store, since, cancellationToken: cancellationToken) is not { } overview)
        {
            await Console.Error.WriteLineAsync("Event collection is not implemented on this platform yet.");
            return 1;
        }

        if (json)
        {
            JsonOutput.Write(Console.Out, new { since, overview.Sources, overview.Analysis, overview.Findings });
        }
        else
        {
            EventsOutput.WriteText(Console.Out, since, overview.Sources, overview.Analysis, overview.Findings, showResolved);
        }

        return 0;
    }
}
