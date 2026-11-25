using SystemTrace.Core.Models;

namespace SystemTrace.Core.Analysis;

/// <summary>Pairs crash dump files with the crashes that name them.</summary>
public static class DumpMatching
{
    /// <summary>
    /// Every dump file on disk (with its crash when one in <paramref name="crashes"/> names it), plus every crash
    /// that names a dump which is no longer on disk. Newest first.
    /// </summary>
    /// <remarks>
    /// Paths are compared ignoring case: the bugcheck report says "C:\WINDOWS\Minidump\..." while the folder
    /// lists as "C:\Windows\Minidump\...", and Windows paths are case-insensitive.
    /// </remarks>
    public static IReadOnlyList<DumpEntry> Match(IReadOnlyList<CrashIncident> crashes, IReadOnlyList<DumpFile> files)
    {
        var byPath = crashes
            .Where(c => c.DumpPath is not null)
            .GroupBy(c => c.DumpPath!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var onDisk = files
            .Select(f => new DumpEntry(f.Modified, Path.GetFileName(f.Path), f.Path, f.SizeBytes, byPath.GetValueOrDefault(f.Path), OnDisk: true))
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
