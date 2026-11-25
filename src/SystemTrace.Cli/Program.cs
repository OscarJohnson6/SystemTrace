using System.CommandLine;
using SystemTrace.Cli;
using SystemTrace.Core.Analysis;

var jsonOption = new Option<bool>("--json")
{
    Description = "Write machine-readable JSON instead of text.",
};

var sinceOption = new Option<string>("--since")
{
    Description = "How far back to look: 90m, 24h, 7d, a date like 2026-10-01, or 'all'.",
    DefaultValueFactory = _ => SinceParser.Default,
};

var infoCommand = new Command("info", "Identify this machine: OS, CPU, memory, and hardware model.")
{
    jsonOption,
};

infoCommand.SetAction(async (parseResult, cancellationToken) =>
{
    var info = await PlatformServices.CreateSystemInfoProvider().GetSystemInfoAsync(cancellationToken);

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

var configCommand = new Command("config", "Snapshot the hardware configuration: firmware, memory speed and voltage, GPU drivers.")
{
    jsonOption,
};

configCommand.SetAction(async (parseResult, cancellationToken) =>
{
    var snapshot = await PlatformServices.CreateConfigurationProvider().GetSnapshotAsync(cancellationToken);

    if (parseResult.GetValue(jsonOption))
    {
        JsonOutput.Write(Console.Out, snapshot);
    }
    else
    {
        ConfigOutput.WriteText(Console.Out, snapshot);
    }

    return 0;
});

var eventsCommand = new Command("events", "Collect crashes, unexpected shutdowns and recurring errors from the system logs.")
{
    sinceOption,
    jsonOption,
};

eventsCommand.SetAction(async (parseResult, cancellationToken) =>
{
    if (!SinceParser.TryParse(parseResult.GetValue(sinceOption), DateTimeOffset.Now, out var since))
    {
        await Console.Error.WriteLineAsync("Invalid --since value. Use 90m, 24h, 7d, a date like 2026-10-01, or 'all'.");
        return 2;
    }

    if (PlatformServices.CreateEventLogProvider() is not { } provider)
    {
        await Console.Error.WriteLineAsync("Event collection is not implemented on this platform yet.");
        return 1;
    }

    var collection = await provider.CollectAsync(since, cancellationToken);
    var analysis = EventAnalyzer.Analyze(collection.Events);

    if (parseResult.GetValue(jsonOption))
    {
        JsonOutput.Write(Console.Out, new { collection.Since, collection.Sources, analysis });
    }
    else
    {
        EventsOutput.WriteText(Console.Out, collection, analysis);
    }

    return 0;
});

var outputOption = new Option<string>("--output", "-o")
{
    Description = "File to write. Defaults to systemtrace-report-<date>-<time>.json in the current folder.",
};

var redactOption = new Option<bool>("--redact")
{
    Description = "Replace the machine name and user name everywhere in the report, including file paths.",
};

var reportCommand = new Command("report", "Write one JSON file with system info, configuration, crashes and recurring errors.")
{
    sinceOption,
    outputOption,
    redactOption,
};

reportCommand.SetAction(async (parseResult, cancellationToken) =>
{
    if (!SinceParser.TryParse(parseResult.GetValue(sinceOption), DateTimeOffset.Now, out var since))
    {
        await Console.Error.WriteLineAsync("Invalid --since value. Use 90m, 24h, 7d, a date like 2026-10-01, or 'all'.");
        return 2;
    }

    return await ReportCommand.RunAsync(since, parseResult.GetValue(outputOption), parseResult.GetValue(redactOption), cancellationToken);
});

var rootCommand = new RootCommand("SystemTrace: cross-platform system diagnostics.")
{
    infoCommand,
    configCommand,
    eventsCommand,
    reportCommand,
};

return await rootCommand.Parse(args).InvokeAsync();
