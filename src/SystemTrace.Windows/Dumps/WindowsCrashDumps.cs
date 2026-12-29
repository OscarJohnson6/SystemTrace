using System.Runtime.Versioning;
using SystemTrace.Core.Interfaces;
using SystemTrace.Core.Models;

namespace SystemTrace.Windows.Dumps;

/// <summary>Minidumps, the administrator helper that reads them, and Microsoft's debugger, as one part of the platform.</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsCrashDumps : ICrashDumps
{
    public string Folder => DumpCopier.MinidumpFolder;

    public string InstallDebuggerCommand => DebuggerInstaller.WingetCommand;

    public IReadOnlyList<DumpFile>? List() => CrashDumpFiles.List();

    public IReadOnlyList<string>? NotYetCopied(string destination) => DumpCopier.NotYetCopied(destination);

    public Task<string?> CopyAsync(string destination, CancellationToken cancellationToken) =>
        DumpCopier.CopyElevatedAsync(destination, cancellationToken);

    public bool TryRunCopyHelper(string[] args, out int exitCode)
    {
        exitCode = 0;
        if (args is not [DumpCopier.ElevatedSwitch, var pipeName])
        {
            return false;
        }

        exitCode = DumpCopier.RunElevatedHelper(pipeName);
        return true;
    }

    public DebuggerAvailability FindDebugger(string debuggerFolder) => WindowsDebugger.Find(debuggerFolder);

    public DebuggerLocation CopyDebuggerEngine(string packageFolder, string version, string debuggerFolder) =>
        WindowsDebugger.CopyWinDbgEngine(packageFolder, version, debuggerFolder);

    public Task<DebuggerInstallOutcome> InstallDebuggerAsync(string debuggerFolder, CancellationToken cancellationToken) =>
        DebuggerInstaller.InstallAsync(debuggerFolder, cancellationToken);

    public Task<string> AnalyzeAsync(
        DebuggerLocation debugger, string dumpPath, string symbolCache, bool useSymbolServer, TimeSpan timeout, CancellationToken cancellationToken) =>
        WindowsDebugger.AnalyzeAsync(debugger, dumpPath, symbolCache, useSymbolServer, timeout, cancellationToken);
}
