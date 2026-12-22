using SystemTrace.Storage;

namespace SystemTrace.Cli;

internal static class History
{
    /// <summary>The database given with --history-db, or the user's own history.</summary>
    public static HistoryStore Open(string? historyPath) => HistoryStore.Open(historyPath ?? HistoryStore.DefaultPath);
}
