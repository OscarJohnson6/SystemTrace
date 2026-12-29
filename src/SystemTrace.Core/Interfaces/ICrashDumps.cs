using SystemTrace.Core.Models;

namespace SystemTrace.Core.Interfaces;

/// <summary>
/// The system's own part of crash dump analysis: finding the files, copying them, and running a debugger. The order of the
/// steps, and what is saved, is the same everywhere (DumpAnalysisService).
/// </summary>
public interface ICrashDumps
{
    /// <summary>Where the system writes them.</summary>
    string Folder { get; }

    /// <summary>Shown to the user and run by <see cref="InstallDebuggerAsync"/>.</summary>
    string InstallDebuggerCommand { get; }

    /// <returns>Newest first; null if they can't be listed.</returns>
    IReadOnlyList<DumpFile>? List();

    /// <summary>Names of dumps without an identical copy in <paramref name="destination"/>; null if they can't be listed.</summary>
    IReadOnlyList<string>? NotYetCopied(string destination);

    /// <summary>Copies them, asking for administrator permission.</summary>
    /// <returns>Null on success, otherwise what went wrong, in words.</returns>
    Task<string?> CopyAsync(string destination, CancellationToken cancellationToken);

    /// <summary>True (with the exit code) if this process was started only to read dumps as administrator, and has now done so.</summary>
    bool TryRunCopyHelper(string[] args, out int exitCode);

    /// <param name="debuggerFolder">SystemTrace's own folder for a copied debugger engine.</param>
    DebuggerAvailability FindDebugger(string debuggerFolder);

    DebuggerLocation CopyDebuggerEngine(string packageFolder, string version, string debuggerFolder);

    Task<DebuggerInstallOutcome> InstallDebuggerAsync(string debuggerFolder, CancellationToken cancellationToken);

    /// <returns>Everything the debugger printed.</returns>
    Task<string> AnalyzeAsync(
        DebuggerLocation debugger, string dumpPath, string symbolCache, bool useSymbolServer, TimeSpan timeout, CancellationToken cancellationToken);
}
