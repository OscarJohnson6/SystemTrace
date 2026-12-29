using System.CommandLine;
using SystemTrace.Cli;
using SystemTrace.Core.Analysis;
using SystemTrace.Services;
using SystemTrace.Storage;

// Started with a UAC prompt only to copy crash dumps (see 'dumps analyze'): do that and nothing else.
if (DumpAnalysisService.TryRunElevatedHelper(args, out var helperExitCode))
{
    return helperExitCode;
}

using var inPlace = ProgramFile.KeepInPlace();

const string InvalidSince = "Invalid --since value. Use 90m, 24h, 7d, a date like 2026-10-01, or 'all'.";

var jsonOption = new Option<bool>("--json")
{
    Description = "Write machine-readable JSON instead of text.",
};

var sinceOption = new Option<string>("--since")
{
    Description = "How far back to look: 90m, 24h, 7d, a date like 2026-10-01, or 'all'.",
    DefaultValueFactory = _ => SinceParser.Default,
};

var historyOption = new Option<string>("--history-db")
{
    Description = $"History database to use. Defaults to {HistoryStore.DefaultPath}.",
    Recursive = true,
};

var atOption = new Option<string>("--at")
{
    Description = "When it happened: a date like 2026-11-08, \"2026-11-08 14:30\", 3d for three days ago. Defaults to now.",
};

// ---- info ----

var infoCommand = new Command("info", "Identify this machine: OS, CPU, memory, and hardware model.") { jsonOption };
infoCommand.SetAction(async (parseResult, cancellationToken) =>
{
    var info = await PlatformServices.Current.SystemInfo.GetSystemInfoAsync(cancellationToken);
    if (parseResult.GetValue(jsonOption))
    {
        JsonOutput.Write(Console.Out, info);
    }
    else
    {
        SystemInfoOutput.WriteText(Console.Out, info);
    }

    return 0;
});

// ---- config ----

var configCommand = new Command("config", "Snapshot the hardware configuration and save it to the history if it changed.") { jsonOption };
configCommand.SetAction(async (parseResult, cancellationToken) =>
{
    var snapshot = await PlatformServices.Current.Configuration.GetSnapshotAsync(cancellationToken);
    using var store = History.OpenToUpdate(parseResult.GetValue(historyOption));
    var saved = store.SaveSnapshotIfChanged(snapshot);

    if (parseResult.GetValue(jsonOption))
    {
        JsonOutput.Write(Console.Out, snapshot);
    }
    else
    {
        ConfigOutput.WriteText(Console.Out, snapshot);
    }

    // Status goes to stderr so --json output stays valid JSON.
    await Console.Error.WriteLineAsync(store.NotSavedNotice is not null
        ? "The configuration was not saved."
        : saved is null
        ? "Configuration unchanged since the last saved snapshot."
        : $"Saved configuration snapshot #{saved.Id} (first snapshot, or the configuration changed).");
    return 0;
});

// ---- events ----

var showResolvedOption = new Option<bool>("--show-resolved")
{
    Description = "Include resolved findings and their old incidents, which are hidden by default.",
};

var eventsCommand = new Command("events", "Crashes, unexpected shutdowns and recurring errors, from the logs and the saved history.")
{
    sinceOption,
    showResolvedOption,
    jsonOption,
};

eventsCommand.SetAction(async (parseResult, cancellationToken) =>
{
    if (!SinceParser.TryParse(parseResult.GetValue(sinceOption), DateTimeOffset.Now, out var since))
    {
        await Console.Error.WriteLineAsync(InvalidSince);
        return 2;
    }

    return await EventsCommand.RunAsync(
        since, parseResult.GetValue(jsonOption), parseResult.GetValue(showResolvedOption), parseResult.GetValue(historyOption), cancellationToken);
});

// ---- report ----

var outputOption = new Option<string>("--output", "-o")
{
    Description = "File to write. Defaults to systemtrace-report-<date>-<time>.json in the current folder.",
};

var includePersonalOption = new Option<bool>("--include-personal")
{
    Description = "Keep personal details in the exported file. They are hidden by default: machine and user names, account IDs, email and MAC addresses, serial numbers.",
};

// Hiding used to be the option. Still accepted, so a command written for an older version keeps working and stays safe.
var redactOption = new Option<bool>("--redact") { Hidden = true };
bool HidesPersonal(ParseResult result) => result.GetValue(redactOption) || !result.GetValue(includePersonalOption);

var reportCommand = new Command("report", "Write one JSON file with system info, configuration, crashes, findings and notes.")
{
    sinceOption,
    outputOption,
    includePersonalOption,
    redactOption,
};

reportCommand.SetAction(async (parseResult, cancellationToken) =>
{
    if (!SinceParser.TryParse(parseResult.GetValue(sinceOption), DateTimeOffset.Now, out var since))
    {
        await Console.Error.WriteLineAsync(InvalidSince);
        return 2;
    }

    return await ReportCommand.RunAsync(
        since, parseResult.GetValue(outputOption), HidesPersonal(parseResult), parseResult.GetValue(historyOption), cancellationToken);
});

// ---- resolve / unresolve ----

var findingIdArgument = new Argument<string>("id") { Description = "The finding id shown in brackets by 'systemtrace events', e.g. 3fa2c1." };
var resolutionNoteOption = new Option<string>("--note") { Description = "What you did, e.g. \"Replaced the power supply\"." };

var resolveCommand = new Command("resolve", "Mark a finding as dealt with. Older occurrences are hidden; new ones are flagged RECURRED.")
{
    findingIdArgument,
    atOption,
    resolutionNoteOption,
};

resolveCommand.SetAction((parseResult, cancellationToken) => HistoryCommands.ResolveAsync(
    parseResult.GetValue(findingIdArgument)!,
    parseResult.GetValue(atOption),
    parseResult.GetValue(resolutionNoteOption),
    parseResult.GetValue(historyOption),
    cancellationToken));

var ignoreCommand = new Command("ignore", "Hide a known, harmless finding for good. Unlike resolve, it is never flagged RECURRED.")
{
    findingIdArgument,
    resolutionNoteOption,
};

ignoreCommand.SetAction((parseResult, cancellationToken) => HistoryCommands.IgnoreAsync(
    parseResult.GetValue(findingIdArgument)!, parseResult.GetValue(resolutionNoteOption), parseResult.GetValue(historyOption), cancellationToken));

var everythingOption = new Option<bool>("--everything")
{
    Description = "Delete the whole history, the copied crash dumps and the stored debugger and symbol files, not only resolutions and ignores.",
};

var yesOption = new Option<bool>("--yes")
{
    Description = "Confirm. Without it, wipe only says what it would do.",
};

var wipeCommand = new Command("wipe", "Clear all resolutions and ignores, or with --everything delete all SystemTrace data.")
{
    everythingOption,
    yesOption,
};

wipeCommand.SetAction((parseResult, _) => HistoryCommands.WipeAsync(
    parseResult.GetValue(everythingOption), parseResult.GetValue(yesOption), parseResult.GetValue(historyOption)));

var unresolveCommand = new Command("unresolve", "Make a resolved or ignored finding active again.") { findingIdArgument };
unresolveCommand.SetAction((parseResult, cancellationToken) =>
    HistoryCommands.UnresolveAsync(parseResult.GetValue(findingIdArgument)!, parseResult.GetValue(historyOption), cancellationToken));

// ---- note ----

var noteTextArgument = new Argument<string>("text") { Description = "What changed, e.g. \"Disabled XMP, RAM now 2133\"." };
var noteAddCommand = new Command("add", "Record a change or observation, to compare stability before and after it.")
{
    noteTextArgument,
    atOption,
};

noteAddCommand.SetAction((parseResult, _) => HistoryCommands.AddNoteAsync(
    parseResult.GetValue(noteTextArgument)!, parseResult.GetValue(atOption), parseResult.GetValue(historyOption)));

var noteListCommand = new Command("list", "List recorded notes.");
noteListCommand.SetAction(parseResult => HistoryCommands.ListNotes(parseResult.GetValue(historyOption)));

var noteCommand = new Command("note", "Record changes you make (BIOS settings, new hardware, driver updates).")
{
    noteAddCommand,
    noteListCommand,
};

// ---- compare / history ----

var compareTargetArgument = new Argument<string>("note-or-date") { Description = "A note number from 'note list', or a date like 2026-11-24." };
var compareCommand = new Command("compare", "Compare crashes, findings and configuration before and after a note or date.")
{
    compareTargetArgument,
};

compareCommand.SetAction((parseResult, cancellationToken) =>
    HistoryCommands.CompareAsync(parseResult.GetValue(compareTargetArgument)!, parseResult.GetValue(historyOption), cancellationToken));

var recordingIdArgument = new Argument<long?>("id")
{
    Description = "A recording number from the list; omit it to list recordings.",
    Arity = ArgumentArity.ZeroOrOne,
};

var recordingOutputOption = new Option<string>("--output", "-o")
{
    Description = "Export the recording to this JSON file: every sample, per-metric statistics, the hardware and events logged meanwhile.",
};

var recordingCommand = new Command("recording", "List live recordings, summarize one (min, average and peak per metric), or export one with -o.")
{
    recordingIdArgument,
    recordingOutputOption,
    includePersonalOption,
    redactOption,
};

recordingCommand.SetAction((parseResult, cancellationToken) => HistoryCommands.ShowRecordingAsync(
    parseResult.GetValue(recordingIdArgument),
    parseResult.GetValue(recordingOutputOption),
    HidesPersonal(parseResult),
    parseResult.GetValue(historyOption),
    cancellationToken));

var secondsOption = new Option<int?>("--seconds") { Description = "Stop after this many seconds. Omit it to record until Ctrl+C." };
var recordCommand = new Command("record", "Record hardware load and the busiest programs to the history, without the desktop app.") { secondsOption };
recordCommand.SetAction((parseResult, cancellationToken) => RecordCommand.RunAsync(
    parseResult.GetValue(secondsOption), parseResult.GetValue(historyOption), cancellationToken));

// ---- problems ----

var problemsCommand = new Command("problems", "What looks wrong, in plain words: what SystemTrace sees, whether it matters, and what to try.") { sinceOption };
problemsCommand.SetAction(async (parseResult, cancellationToken) =>
{
    if (!SinceParser.TryParse(parseResult.GetValue(sinceOption), DateTimeOffset.Now, out var since))
    {
        await Console.Error.WriteLineAsync(InvalidSince);
        return 2;
    }

    return await ProblemsCommand.RunAsync(since, parseResult.GetValue(historyOption), cancellationToken);
});

// ---- changes ----

var allChangesOption = new Option<bool>("--all") { Description = "Include routine changes: Defender definitions, Store apps, and on Linux the parts programs bring along." };
var changesCommand = new Command("changes", "Updates, drivers, services and programs installed or removed, from the system's logs.")
{
    sinceOption,
    allChangesOption,
};

changesCommand.SetAction(async (parseResult, cancellationToken) =>
{
    if (!SinceParser.TryParse(parseResult.GetValue(sinceOption), DateTimeOffset.Now, out var since))
    {
        await Console.Error.WriteLineAsync(InvalidSince);
        return 2;
    }

    return await ChangesCommand.RunAsync(since, parseResult.GetValue(allChangesOption), parseResult.GetValue(historyOption), cancellationToken);
});

// ---- dumps ----

var stackOption = new Option<bool>("--stack") { Description = "Also show the crashing thread's call stack from the debugger." };
var dumpsCommand = new Command("dumps", "List crash dump files, the crash each belongs to, and what analysis found.") { stackOption };
dumpsCommand.SetAction((parseResult, cancellationToken) =>
    DumpsCommands.ListAsync(parseResult.GetValue(historyOption), parseResult.GetValue(stackOption), cancellationToken));

var noSymbolServerOption = new Option<bool>("--no-symbol-server")
{
    Description = "Don't download Windows symbols from Microsoft's symbol server. The analysis is much weaker without them.",
};
var reanalyzeOption = new Option<bool>("--reanalyze") { Description = "Analyze every copied dump again, not only new ones." };
var dumpsAnalyzeCommand = new Command("analyze", "Copy new crash dumps (asks for administrator permission) and analyze them.")
{
    noSymbolServerOption,
    reanalyzeOption,
};
dumpsAnalyzeCommand.SetAction((parseResult, cancellationToken) => DumpsCommands.AnalyzeAsync(
    parseResult.GetValue(historyOption), parseResult.GetValue(noSymbolServerOption), parseResult.GetValue(reanalyzeOption), cancellationToken));
dumpsCommand.Subcommands.Add(dumpsAnalyzeCommand);

// ---- scan / inventory ----

var noDumpsOption = new Option<bool>("--no-dumps") { Description = "Don't analyze crash dumps during the scan." };
var scanCommand = new Command("scan", "Deep scan: save an inventory of drivers, programs, services and startup entries, and analyze new crash dumps at the same time.")
{
    noDumpsOption,
    noSymbolServerOption,
};
scanCommand.SetAction((parseResult, cancellationToken) => ScanCommands.ScanAsync(
    parseResult.GetValue(noDumpsOption), parseResult.GetValue(noSymbolServerOption), parseResult.GetValue(historyOption), cancellationToken));

var inventoryIdArgument = new Argument<long?>("id") { Description = "A scan number from the list; omit it to list scans.", Arity = ArgumentArity.ZeroOrOne };
var categoryOption = new Option<string>("--category") { Description = "List one category: drivers, programs, services or startup." };
var inventoryOutputOption = new Option<string>("--output", "-o") { Description = "Export the scan and its differences from the previous scan to a JSON file." };
var inventoryCommand = new Command("inventory", "List saved scans, or show one and what changed since the scan before it.")
{
    inventoryIdArgument,
    categoryOption,
    inventoryOutputOption,
    includePersonalOption,
    redactOption,
};
inventoryCommand.SetAction((parseResult, _) => ScanCommands.InventoryAsync(
    parseResult.GetValue(inventoryIdArgument), parseResult.GetValue(categoryOption), parseResult.GetValue(inventoryOutputOption), HidesPersonal(parseResult), parseResult.GetValue(historyOption)));

// Left out of the help where the system doesn't have them; typed anyway, they still say why.
dumpsCommand.Hidden = PlatformServices.Current.CrashDumps is null;
scanCommand.Hidden = inventoryCommand.Hidden = !DeepScan.IsSupported;

var historyCommand = new Command("history", "Show what the local history database holds.");
historyCommand.SetAction(parseResult => HistoryCommands.ShowHistory(parseResult.GetValue(historyOption)));

var rootCommand = new RootCommand("SystemTrace: cross-platform system diagnostics.")
{
    historyOption,
    infoCommand,
    configCommand,
    eventsCommand,
    reportCommand,
    resolveCommand,
    ignoreCommand,
    unresolveCommand,
    wipeCommand,
    noteCommand,
    compareCommand,
    recordCommand,
    recordingCommand,
    problemsCommand,
    changesCommand,
    dumpsCommand,
    scanCommand,
    inventoryCommand,
    historyCommand,
};

try
{
    return await rootCommand.Parse(args).InvokeAsync(new InvocationConfiguration { EnableDefaultExceptionHandler = false });
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
{
    // Expected on some PCs (a file or folder this user may not use): the reason is enough, a stack trace isn't.
    await Console.Error.WriteLineAsync(ex.Message);
    return 1;
}
catch (OperationCanceledException)
{
    return 1; // Ctrl+C.
}
