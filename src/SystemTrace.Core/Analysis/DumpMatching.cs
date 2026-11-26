using SystemTrace.Core.Models;

namespace SystemTrace.Core.Analysis;

/// <summary>Pairs crash dump files with the crashes that name them.</summary>
public static class DumpMatching
{
    /// <summary>
    /// The dump files that belong to the period shown (with their crash when one in <paramref name="crashes"/> names
    /// it), plus every crash that names a dump which is no longer on disk. Newest first.
    /// </summary>
    /// <param name="since">Start of the period; null for all history. A file written before it is left out...</param>
    /// <param name="until">End of the period; null for now.</param>
    /// <remarks>
    /// ...unless a crash in the period names it: Windows writes the file at the crash and logs the crash at the next
    /// boot, so the two times differ and the crash is the one the period is about.
    /// Paths are compared ignoring case: the bugcheck report says "C:\WINDOWS\Minidump\..." while the folder
    /// lists as "C:\Windows\Minidump\...", and Windows paths are case-insensitive.
    /// </remarks>
    public static IReadOnlyList<DumpEntry> Match(
        IReadOnlyList<CrashIncident> crashes, IReadOnlyList<DumpFile> files, DateTimeOffset? since = null, DateTimeOffset? until = null)
    {
        var byPath = crashes
            .Where(c => c.DumpPath is not null)
            .GroupBy(c => c.DumpPath!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        bool InPeriod(DateTimeOffset time) => (since is null || time >= since) && (until is null || time <= until);

        var onDisk = files
            .Select(f => new DumpEntry(f.Modified, Path.GetFileName(f.Path), f.Path, f.SizeBytes, byPath.GetValueOrDefault(f.Path), OnDisk: true))
            .Where(d => d.Crash is not null || InPeriod(d.Time))
            .ToList();

        var filePaths = files.Select(f => f.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var missing = byPath
            .Where(kv => !filePaths.Contains(kv.Key))
            .Select(kv => new DumpEntry(kv.Value.DetectedAt, FileName(kv.Key), kv.Key, null, kv.Value, OnDisk: false));

        return onDisk.Concat(missing).OrderByDescending(d => d.Time).ToList();
    }

    // Dump paths are Windows paths even when tested elsewhere, so split on both separators.
    private static string FileName(string path) => path.Split('\\', '/')[^1];
}
