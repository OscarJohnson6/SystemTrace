using System.Globalization;

namespace SystemTrace.Core.Models;

/// <summary>
/// What a kernel crash dump's own header says: written by Windows at the moment of the crash, so it is the most
/// direct record of the stop code, independent of the event log entry made at the next boot.
/// </summary>
/// <param name="BuildNumber">The Windows build that crashed, e.g. 26300.</param>
/// <param name="DumpTypeCode">The header's raw dump type; see <see cref="DumpTypeName"/>.</param>
/// <param name="CrashTime">The system time recorded in the dump: when the crash happened, not when it was logged.</param>
/// <param name="LoadedDrivers">Driver file names a small dump lists as loaded at the crash (empty for other dump types).</param>
public sealed record DumpHeaderInfo(
    uint MajorVersion,
    uint BuildNumber,
    string? Machine,
    uint Processors,
    BugCheck BugCheck,
    uint DumpTypeCode,
    DateTimeOffset? CrashTime,
    IReadOnlyList<string> LoadedDrivers)
{
    public string DumpTypeName => DumpTypeCode switch
    {
        1 => "Complete memory dump",
        2 => "Kernel memory dump",
        4 => "Small memory dump (minidump)",
        5 => "Complete memory dump (bitmap)",
        6 => "Kernel memory dump (bitmap)",
        _ => string.Create(CultureInfo.InvariantCulture, $"Dump type {DumpTypeCode}"),
    };
}

/// <summary>
/// The key fields of the Windows debugger's "!analyze -v" for a dump. This is the debugger's interpretation, not
/// proof: it names where the crash surfaced, which is often, but not always, the cause.
/// </summary>
/// <param name="ModuleName">The module the debugger blames, e.g. "nt" (the kernel) or a driver like "nvlddmkm".</param>
/// <param name="ImageName">That module's file, e.g. "ntkrnlmp.exe" or "nvlddmkm.sys".</param>
/// <param name="SymbolName">The function, e.g. "nt!MiDeleteVa+153".</param>
/// <param name="ProcessName">The process running on the crashing processor.</param>
/// <param name="FailureBucket">Microsoft's classification of the crash; identical buckets are the same crash.</param>
/// <param name="Stack">The crashing thread's call stack, innermost first, as function names.</param>
/// <param name="SymbolsMissing">The debugger reported missing or wrong symbols, which makes the blamed module unreliable.</param>
public sealed record DebuggerFindings(
    string? ModuleName,
    string? ImageName,
    string? ImageVersion,
    string? SymbolName,
    string? ProcessName,
    string? FailureBucket,
    IReadOnlyList<string> Stack,
    bool SymbolsMissing)
{
    /// <summary>Is the blamed module Windows' own kernel? Then the true cause is usually elsewhere (a driver or hardware).</summary>
    public bool BlamesKernel => ModuleName is "nt" || ImageName is "ntkrnlmp.exe" or "ntoskrnl.exe";
}

/// <summary>Everything SystemTrace learned from one dump file, kept so it outlives Windows deleting the file.</summary>
/// <param name="FileName">E.g. "112426-11703-01.dmp"; unique, as Windows names minidumps by date and a counter.</param>
/// <param name="OriginalPath">Where Windows wrote it, e.g. "C:\Windows\Minidump\112426-11703-01.dmp".</param>
public sealed record DumpAnalysis(string FileName, string OriginalPath, long SizeBytes, DateTimeOffset Modified, DateTimeOffset AnalyzedAt)
{
    public DumpHeaderInfo? Header { get; init; }

    /// <summary>Why the header couldn't be read, e.g. an incomplete file.</summary>
    public string? HeaderError { get; init; }

    public DebuggerFindings? Debugger { get; init; }

    /// <summary>Why there is no debugger analysis: none installed, it failed, or it timed out.</summary>
    public string? DebuggerError { get; init; }

    /// <summary>The debugger version used, so a later, better analysis can be told apart.</summary>
    public string? DebuggerVersion { get; init; }
}
