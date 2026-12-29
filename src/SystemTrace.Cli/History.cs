using SystemTrace.Storage;

namespace SystemTrace.Cli;

internal static class History
{
    /// <summary>The database given with --history-db, or the user's own history.</summary>
    public static HistoryStore Open(string? historyPath) => HistoryStore.Open(historyPath ?? HistoryStore.DefaultPath);

    /// <summary>For commands that only show what's stored: they still work when the history can't be written to.</summary>
    public static HistoryStore OpenForReading(string? historyPath) => Announce(HistoryStore.OpenForReading(historyPath ?? HistoryStore.DefaultPath));

    /// <summary>For commands that read the logs first and then show the result.</summary>
    public static HistoryStore OpenToUpdate(string? historyPath) => Announce(HistoryStore.OpenToUpdate(historyPath ?? HistoryStore.DefaultPath));

    // To stderr, so --json output stays valid JSON.
    private static HistoryStore Announce(HistoryStore store)
    {
        if (store.NotSavedNotice is { } notice)
        {
            Console.Error.WriteLine($"Note: {notice}");
            Console.Error.WriteLine();
        }

        return store;
    }
}
