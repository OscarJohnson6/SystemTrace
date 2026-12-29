using SystemTrace.Storage;

namespace SystemTrace.Services;

/// <summary>"Delete all data": the history database and the folders dump analysis fills next to it.</summary>
public static class DataRemoval
{
    /// <summary>
    /// The folders to delete along with a history: copied crash dumps, the debugger copy and downloaded symbols. Only
    /// for the default history, whose folder belongs to SystemTrace. A database opened with --history-db can be anywhere,
    /// next to someone's own "dumps" folder, so there only the database itself is deleted.
    /// </summary>
    public static IReadOnlyList<string> Folders(string historyPath) => Folders(historyPath, HistoryStore.DefaultPath);

    internal static IReadOnlyList<string> Folders(string historyPath, string defaultPath) =>
        string.Equals(Path.GetFullPath(historyPath), Path.GetFullPath(defaultPath), StringComparison.OrdinalIgnoreCase)
            ? new[]
            {
                DumpAnalysisService.DumpsFolder(historyPath),
                DumpAnalysisService.DebuggerFolder(historyPath),
                DumpAnalysisService.SymbolCache(historyPath),
            }.Where(Directory.Exists).ToList()
            : [];

    /// <summary>
    /// Deletes the history, then those folders. Nothing may have it open. The history goes first: on Windows a file in use
    /// can't be deleted, and then nothing at all is lost.
    /// </summary>
    /// <returns>What was deleted.</returns>
    /// <exception cref="IOException">A file is in use, e.g. by a second SystemTrace.</exception>
    /// <exception cref="UnauthorizedAccessException">A file can't be deleted.</exception>
    public static IReadOnlyList<string> DeleteAll(string historyPath) => DeleteAll(historyPath, HistoryStore.DefaultPath);

    internal static IReadOnlyList<string> DeleteAll(string historyPath, string defaultPath)
    {
        var deleted = HistoryStore.DeleteDatabase(historyPath);
        foreach (var folder in Folders(historyPath, defaultPath))
        {
            Directory.Delete(folder, recursive: true);
            deleted.Add(folder);
        }

        HistoryStore.DeleteDatabase(historyPath); // Its folder may only be empty, and so removable, now.
        return deleted;
    }
}
