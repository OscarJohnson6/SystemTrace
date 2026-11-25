namespace SystemTrace.Core.Models;

/// <summary>A crash dump file on disk: Windows' snapshot of memory at a crash, the input for debuggers like WinDbg.</summary>
public sealed record DumpFile(string Path, long SizeBytes, DateTimeOffset Modified);

/// <summary>
/// A crash dump as the user needs to see it: the file, the crash it belongs to, or both. A crash whose dump
/// Windows has since deleted appears with <see cref="OnDisk"/> false, so it's clear the evidence is gone.
/// </summary>
/// <param name="Time">The file's time, or the crash's when the file is gone.</param>
/// <param name="Crash">The kernel crash that names this file, if it's in the period shown.</param>
public sealed record DumpEntry(DateTimeOffset Time, string FileName, string? Path, long? SizeBytes, CrashIncident? Crash, bool OnDisk);
