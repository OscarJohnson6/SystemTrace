using SystemTrace.Core;
using System.Globalization;
using SystemTrace.Core.Analysis;
using SystemTrace.Core.Models;
using SystemTrace.Services;
using SystemTrace.Storage;

namespace SystemTrace.Cli;

/// <summary>"dumps" (list crash dumps and what's known about each) and "dumps analyze".</summary>
internal static class DumpsCommands
{
    public static async Task<int> ListAsync(string? historyPath, bool showStack, CancellationToken cancellationToken)
    {
        using var store = History.Open(historyPath);
        var events = store.GetEvents();
        var crashes = EventAnalyzer.Analyze(events).Crashes;
        var onDisk = PlatformServices.ListCrashDumps();
        var entries = DumpMatching.Match(crashes, onDisk ?? []);
        var analyses = store.GetDumpAnalyses().ToDictionary(a => a.FileName, StringComparer.OrdinalIgnoreCase);

        // Copies kept by SystemTrace whose original Windows has deleted, and no crash in the history names.
        var listed = entries.Select(e => e.FileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var orphans = analyses.Values.Where(a => !listed.Contains(a.FileName)).ToList();

        if (entries.Count == 0 && orphans.Count == 0)
        {
            Console.WriteLine(onDisk is null ? "Crash dumps can't be listed on this system yet, so there may be some." : "No crash dumps found.");
            return 0;
        }

        foreach (var entry in entries)
        {
            var where = entry.OnDisk ? $"{ByteSize.Text(entry.SizeBytes.GetValueOrDefault())}" : "deleted by Windows";
            Console.WriteLine($"{TextFormat.DateTime(entry.Time)}  {entry.FileName}  ({where})");
            if (entry.Crash?.BugCheck is { } logged)
            {
                Console.WriteLine($"    Logged crash:  {logged}");
            }

            if (!entry.OnDisk && !analyses.ContainsKey(entry.FileName))
            {
                Console.WriteLine("    Can't be analyzed: Windows deleted the file before SystemTrace copied it.");
                continue;
            }

            WriteAnalysis(analyses.GetValueOrDefault(entry.FileName), entry.Crash?.BugCheck, showStack);
        }

        foreach (var analysis in orphans)
        {
            Console.WriteLine($"{TextFormat.DateTime(analysis.Modified)}  {analysis.FileName}  (copy kept by SystemTrace)");
            WriteAnalysis(analysis, null, showStack);
        }

        var status = DumpAnalysisService.GetStatus(store);
        if (status.ToCopy.Count > 0 || status.ToAnalyze.Count > 0)
        {
            Console.WriteLine();
            Console.WriteLine($"{status.ToCopy.Count + status.ToAnalyze.Count} dump(s) not analyzed yet. Run: systemtrace dumps analyze");
        }

        await Task.CompletedTask;
        return 0;
    }

    public static async Task<int> AnalyzeAsync(string? historyPath, bool noSymbolServer, bool reanalyze, CancellationToken cancellationToken)
    {
        using var store = History.Open(historyPath);
        var status = DumpAnalysisService.GetStatus(store);
        if (!status.Supported)
        {
            await Console.Error.WriteLineAsync("Crash dump analysis is only implemented on Windows.");
            return 2;
        }

        // Say what will happen before it happens: a UAC prompt, a large copy, network use.
        if (status.ToCopy.Count > 0)
        {
            Console.WriteLine($"{status.ToCopy.Count} new dump(s) to copy to {DumpAnalysisService.DumpsFolder(store.DatabasePath)}. "
                + "Windows' Minidump folder is readable only by administrators, so Windows will ask for permission to copy them.");
        }

        var debugger = status.Debugger;
        var copyEngine = debugger?.Ready is null && debugger?.WinDbgPackageFolder is not null;
        if (copyEngine)
        {
            Console.WriteLine($"Copying WinDbg {debugger!.WinDbgVersion}'s debugger engine ({ByteSize.Text(debugger.CopySizeBytes)}) into "
                + $"{DumpAnalysisService.DebuggerFolder(store.DatabasePath)}, once: Windows doesn't let other programs run it from its app package.");
        }
        else if (debugger?.Ready is { } ready)
        {
            Console.WriteLine($"Debugger: {ready.Source}.");
        }
        else
        {
            Console.WriteLine("No Windows debugger found, so only each dump's header will be read. For a full analysis, install WinDbg "
                + "(winget install Microsoft.WinDbg) and run this again.");
        }

        if (!noSymbolServer && (debugger?.Ready is not null || copyEngine))
        {
            Console.WriteLine("Symbols for Windows' own files are downloaded from Microsoft's symbol server (msdl.microsoft.com) and cached; "
                + "only file names and IDs are sent, never the dump. Use --no-symbol-server to skip this.");
        }

        var progress = new Progress<DumpAnalysisProgress>(p => Console.WriteLine($"  {p.Message}"));
        var run = await DumpAnalysisService.RunAsync(store, copyEngine, !noSymbolServer, reanalyze, progress, cancellationToken);
        if (run.Problem is not null)
        {
            await Console.Error.WriteLineAsync(run.Problem);
            return 1;
        }

        Console.WriteLine(run.Analyzed == 0
            ? "Nothing new to analyze. Use --reanalyze to analyze every copied dump again."
            : $"Analyzed {run.Analyzed} dump(s), {run.WithDebugger} with the debugger. See them with: systemtrace dumps");
        return 0;
    }

    private static void WriteAnalysis(DumpAnalysis? analysis, BugCheck? logged, bool showStack)
    {
        if (analysis is null)
        {
            Console.WriteLine("    Not analyzed yet.");
            return;
        }

        if (analysis.Header is { } header)
        {
            var time = header.CrashTime is { } at ? $", crashed {TextFormat.DateTime(at)}" : string.Empty;
            Console.WriteLine($"    Dump header:   {header.BugCheck}");
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"                   {header.DumpTypeName}, Windows build {header.BuildNumber}, {header.Processors} processors{time}"));
            if (logged is not null && logged.Code != header.BugCheck.Code)
            {
                Console.WriteLine("    NOTE: the dump's stop code differs from the one logged for this crash.");
            }
        }
        else if (analysis.HeaderError is { } headerError)
        {
            Console.WriteLine($"    Dump header:   unreadable: {headerError}");
        }

        if (analysis.Debugger is { } debugger)
        {
            var blamed = debugger.ImageName ?? debugger.ModuleName ?? "nothing named";
            Console.WriteLine($"    Debugger:      blames {blamed}" + (debugger.SymbolName is null ? string.Empty : $" at {debugger.SymbolName}"));
            if (debugger.ProcessName is not null)
            {
                Console.WriteLine($"                   process {debugger.ProcessName}");
            }

            if (debugger.FailureBucket is not null)
            {
                Console.WriteLine($"                   bucket {debugger.FailureBucket}");
            }

            if (debugger.BlamesKernel)
            {
                Console.WriteLine("                   Windows' kernel itself is blamed; the real cause is usually a driver or hardware (e.g. memory) it tripped over.");
            }

            if (debugger.SymbolsMissing)
            {
                Console.WriteLine("    NOTE: the debugger reported missing symbols, so what it blames is less reliable.");
            }

            if (showStack)
            {
                foreach (var frame in debugger.Stack)
                {
                    Console.WriteLine($"                   {frame}");
                }
            }
        }
        else if (analysis.DebuggerError is { } error)
        {
            Console.WriteLine($"    Debugger:      {error}");
        }
    }
}
