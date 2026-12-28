using System.Runtime.Versioning;
using SystemTrace.Core;
using SystemTrace.Core.Analysis;
using SystemTrace.Core.Models;
using SystemTrace.Storage;
using SystemTrace.Windows.Dumps;

namespace SystemTrace.Services;

/// <summary>Where crash dump analysis stands on this PC, to explain the steps before anything happens.</summary>
/// <param name="ToCopy">Dumps in Windows' Minidump folder not yet copied; copying them needs administrator permission.</param>
/// <param name="ToAnalyze">Copied dumps without a debugger analysis yet (or without any analysis).</param>
/// <param name="Debugger">What can run "!analyze -v", if anything.</param>
public sealed record DumpAnalysisStatus(IReadOnlyList<string> ToCopy, IReadOnlyList<string> ToAnalyze, DebuggerAvailability? Debugger, bool Supported);

/// <summary>Progress: in words for a status line, and as counts for a progress bar.</summary>
/// <param name="Done">Dumps finished so far in this run.</param>
/// <param name="Total">Dumps this run will analyze; 0 while still copying or preparing.</param>
/// <param name="CurrentFile">The dump being analyzed now, if any.</param>
public sealed record DumpAnalysisProgress(string Message, int Done = 0, int Total = 0, string? CurrentFile = null);

/// <param name="Analyzed">Dumps analyzed in this run.</param>
/// <param name="Problem">The step that stopped the run, if one did (e.g. permission declined).</param>
public sealed record DumpAnalysisRun(int Analyzed, int WithDebugger, string? Problem);

/// <summary>
/// Crash dump analysis, shared by the CLI and the desktop app. Three steps, each explained before it runs:
/// copy the dumps out of the administrator-only Minidump folder (one UAC prompt); read each dump's header (no
/// tools needed); and, when a Windows debugger is available, run its "!analyze -v" and keep the key findings.
/// </summary>
/// <remarks>
/// Copies live next to the history database in a "dumps" folder, so the evidence outlives Windows' own cleanup
/// of old minidumps. Windows only.
/// </remarks>
public static class DumpAnalysisService
{
    /// <summary>A first analysis downloads several hundred MB of symbols; later ones reuse them.</summary>
    public static readonly TimeSpan DebuggerTimeout = TimeSpan.FromMinutes(10);

    public static string DumpsFolder(string historyPath) => Path.Combine(DataFolder(historyPath), "dumps");

    public static string DebuggerFolder(string historyPath) => Path.Combine(DataFolder(historyPath), "debugger");

    public static string SymbolCache(string historyPath) => Path.Combine(DataFolder(historyPath), "symbols");

    /// <summary>The app's half of the elevated copy: true (with the exit code) if this process was started only to read dumps.</summary>
    public static bool TryRunElevatedHelper(string[] args, out int exitCode)
    {
        exitCode = 0;
        if (OperatingSystem.IsWindows() && args is [DumpCopier.ElevatedSwitch, var pipeName])
        {
            exitCode = DumpCopier.RunElevatedHelper(pipeName);
            return true;
        }

        return false;
    }

    /// <summary>The command shown to the user and run by <see cref="InstallDebuggerAsync"/>.</summary>
    public static string InstallDebuggerCommand => DebuggerInstaller.WingetCommand;

    /// <summary>
    /// Installs WinDbg with winget in a visible window (or opens its Store page if winget is missing).
    /// Null on systems other than Windows.
    /// </summary>
    public static async Task<DebuggerInstallOutcome?> InstallDebuggerAsync(string historyPath, CancellationToken cancellationToken = default) =>
        OperatingSystem.IsWindows()
            ? await DebuggerInstaller.InstallAsync(DebuggerFolder(historyPath), cancellationToken).ConfigureAwait(false)
            : null;

    public static DumpAnalysisStatus GetStatus(HistoryStore store)
    {
        if (!OperatingSystem.IsWindows())
        {
            return new([], [], null, Supported: false);
        }

        return WindowsStatus(store);
    }

    /// <summary>Whether WinDbg or another Windows debugger is available, installed or as SystemTrace's own copy of its engine.</summary>
    public static bool HasDebugger(string historyPath) =>
        OperatingSystem.IsWindows() && WindowsDebugger.Find(DebuggerFolder(historyPath)) is { Ready: not null } or { WinDbgPackageFolder: not null };

    /// <summary>Runs the steps: copy (asking for permission only if there's something new to copy), then analyze.</summary>
    /// <param name="copyEngine">Copy the installed WinDbg's engine if that's the only way to run the debugger.</param>
    /// <param name="useSymbolServer">Download Windows symbols from Microsoft; see <see cref="WindowsDebugger.AnalyzeAsync"/>.</param>
    /// <param name="reanalyze">Analyze every copied dump again, e.g. after installing a debugger.</param>
    public static async Task<DumpAnalysisRun> RunAsync(
        HistoryStore store, bool copyEngine, bool useSymbolServer, bool reanalyze, IProgress<DumpAnalysisProgress>? progress, CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows())
        {
            return new(0, 0, "Crash dump analysis is only implemented on Windows.");
        }

        return await RunOnWindowsAsync(store, copyEngine, useSymbolServer, reanalyze, progress, cancellationToken);
    }

    [SupportedOSPlatform("windows")]
    private static DumpAnalysisStatus WindowsStatus(HistoryStore store)
    {
        var dumps = DumpsFolder(store.DatabasePath);
        var analyses = store.GetDumpAnalyses().ToDictionary(a => a.FileName, StringComparer.OrdinalIgnoreCase);
        var copied = Directory.Exists(dumps) ? Directory.GetFiles(dumps, "*.dmp").Select(Path.GetFileName).OfType<string>().ToList() : [];
        var toAnalyze = copied.Where(name => analyses.GetValueOrDefault(name) is not { Debugger: not null }).ToList();
        return new(DumpCopier.NotYetCopied(dumps) ?? [], toAnalyze, WindowsDebugger.Find(DebuggerFolder(store.DatabasePath)), Supported: true);
    }

    [SupportedOSPlatform("windows")]
    private static async Task<DumpAnalysisRun> RunOnWindowsAsync(
        HistoryStore store, bool copyEngine, bool useSymbolServer, bool reanalyze, IProgress<DumpAnalysisProgress>? progress, CancellationToken cancellationToken)
    {
        var dumps = DumpsFolder(store.DatabasePath);
        if (DumpCopier.NotYetCopied(dumps) is { Count: > 0 } toCopy)
        {
            progress?.Report(new($"Copying {toCopy.Count} dump(s) from {DumpCopier.MinidumpFolder}; Windows asks for administrator permission..."));
            if (await DumpCopier.CopyElevatedAsync(dumps, cancellationToken) is { } problem)
            {
                return new(0, 0, problem);
            }
        }

        var availability = WindowsDebugger.Find(DebuggerFolder(store.DatabasePath));
        var debugger = availability.Ready;
        if (copyEngine && availability is { WinDbgPackageFolder: { } package, WinDbgVersion: { } version })
        {
            progress?.Report(new($"Copying WinDbg {version}'s debugger engine ({ByteSize.Text(availability.CopySizeBytes)}, once)..."));
            debugger = await Task.Run(() => WindowsDebugger.CopyWinDbgEngine(package, version, DebuggerFolder(store.DatabasePath)), cancellationToken);
        }

        var analyses = store.GetDumpAnalyses().ToDictionary(a => a.FileName, StringComparer.OrdinalIgnoreCase);
        var files = Directory.Exists(dumps) ? new DirectoryInfo(dumps).GetFiles("*.dmp").OrderBy(f => f.LastWriteTimeUtc).ToList() : [];
        var pending = files
            .Where(f => reanalyze || analyses.GetValueOrDefault(f.Name) is not { } done || (done.Debugger is null && debugger is not null))
            .ToList();

        int analyzed = 0, withDebugger = 0;
        foreach (var file in pending)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new(
                $"Analyzing {analyzed + 1} of {pending.Count}: {file.Name}"
                    + (debugger is not null && useSymbolServer && analyzed == 0 ? " (the first one also downloads Windows symbols)" : string.Empty),
                analyzed,
                pending.Count,
                file.Name));

            var (analysis, output) = await AnalyzeFileAsync(file, debugger, store, useSymbolServer, cancellationToken);
            store.SaveDumpAnalysis(analysis, output);
            analyzed++;
            withDebugger += analysis.Debugger is null ? 0 : 1;
            progress?.Report(new($"Analyzed {analyzed} of {pending.Count}", analyzed, pending.Count));
        }

        return new(analyzed, withDebugger, null);
    }

    [SupportedOSPlatform("windows")]
    private static async Task<(DumpAnalysis Analysis, string? Output)> AnalyzeFileAsync(
        FileInfo file, DebuggerLocation? debugger, HistoryStore store, bool useSymbolServer, CancellationToken cancellationToken)
    {
        var analysis = new DumpAnalysis(
            file.Name, Path.Combine(DumpCopier.MinidumpFolder, file.Name), file.Length, new DateTimeOffset(file.LastWriteTime), DateTimeOffset.Now);

        try
        {
            await using var stream = file.OpenRead();
            analysis = analysis with { Header = KernelDumpReader.Read(stream) };
        }
        catch (Exception ex) when (ex is FormatException or IOException or EndOfStreamException)
        {
            analysis = analysis with { HeaderError = ex.Message };
        }

        if (debugger is null)
        {
            return (analysis with { DebuggerError = "No Windows debugger is available, so only the dump's header was read." }, null);
        }

        try
        {
            var output = await WindowsDebugger.AnalyzeAsync(
                debugger, file.FullName, SymbolCache(store.DatabasePath), useSymbolServer, DebuggerTimeout, cancellationToken);
            var findings = DebuggerOutputParser.Parse(output);
            return (analysis with
            {
                Debugger = findings,
                DebuggerVersion = debugger.Version,
                DebuggerError = findings is null ? "The debugger ran but produced no analysis; its output is kept." : null,
            }, output);
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return (analysis with { DebuggerError = ex.Message, DebuggerVersion = debugger.Version }, null);
        }
    }

    private static string DataFolder(string historyPath) => Path.GetDirectoryName(Path.GetFullPath(historyPath))!;
}
