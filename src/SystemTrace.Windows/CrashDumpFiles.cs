using System.Runtime.Versioning;
using SystemTrace.Core.Models;

namespace SystemTrace.Windows;

/// <summary>
/// Lists Windows kernel crash dumps: small "minidumps" in %SystemRoot%\Minidump, and the full or kernel dump
/// %SystemRoot%\MEMORY.DMP. Listing needs no administrator rights; opening the files does.
/// </summary>
[SupportedOSPlatform("windows")]
public static class CrashDumpFiles
{
    /// <returns>The dumps found, newest first; null if the folder couldn't be listed.</returns>
    public static IReadOnlyList<DumpFile>? List()
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        try
        {
            var minidumps = new DirectoryInfo(Path.Combine(windows, "Minidump"));
            var files = minidumps.Exists ? minidumps.GetFiles("*.dmp").ToList() : [];

            var full = new FileInfo(Path.Combine(windows, "MEMORY.DMP"));
            if (full.Exists)
            {
                files.Add(full);
            }

            return files
                .Select(f => new DumpFile(f.FullName, f.Length, new DateTimeOffset(f.LastWriteTime)))
                .OrderByDescending(d => d.Modified)
                .ToList();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }
}
