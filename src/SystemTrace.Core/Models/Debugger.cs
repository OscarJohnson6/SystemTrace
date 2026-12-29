namespace SystemTrace.Core.Models;

/// <summary>A runnable console debugger (cdb.exe) and where it came from.</summary>
/// <param name="Source">E.g. "WinDbg 1.2611.4001.0 (copied engine)" or "Windows SDK Debugging Tools".</param>
public sealed record DebuggerLocation(string CdbPath, string Source, string Version);

/// <summary>What could be used to analyze dumps on this PC.</summary>
/// <param name="Ready">A debugger that can run now.</param>
/// <param name="WinDbgPackageFolder">An installed WinDbg (Microsoft Store / winget) whose engine could be copied, when none is ready.</param>
/// <param name="CopySizeBytes">How much copying that engine takes.</param>
public sealed record DebuggerAvailability(DebuggerLocation? Ready, string? WinDbgPackageFolder, string? WinDbgVersion, long CopySizeBytes);

/// <summary>How a request to install WinDbg ended.</summary>
public enum DebuggerInstallOutcome
{
    /// <summary>winget ran and reported success.</summary>
    Installed,

    /// <summary>winget ran but reported a failure, or the window was closed before it finished.</summary>
    Failed,

    /// <summary>winget isn't available, so the Microsoft Store page was opened instead.</summary>
    OpenedStore,
}
