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

    /// <summary>Deletes those folders. The database is separate, because it can only go once nothing has it open.</summary>
    /// <exception cref="IOException">A file is in use, e.g. while a dump is being analyzed.</exception>
    /// <exception cref="UnauthorizedAccessException">A file can't be deleted.</exception>
    public static IReadOnlyList<string> DeleteFolders(string historyPath) => DeleteFolders(historyPath, HistoryStore.DefaultPath);

    internal static IReadOnlyList<string> DeleteFolders(string historyPath, string defaultPath)
    {
        var folders = Folders(historyPath, defaultPath);
        foreach (var folder in folders)
        {
            Directory.Delete(folder, recursive: true);
        }

        return folders;
    }
}
