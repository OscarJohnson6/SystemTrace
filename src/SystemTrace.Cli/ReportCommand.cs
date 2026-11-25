using System.Globalization;
using System.Reflection;
using System.Text;
using SystemTrace.Core.Analysis;
using SystemTrace.Core.Models;
using SystemTrace.Core.Reporting;
using SystemTrace.Storage;

namespace SystemTrace.Cli;

/// <summary>Runs every collector once and writes a single self-contained JSON report.</summary>
internal static class ReportCommand
{
    public static async Task<int> RunAsync(
        DateTimeOffset? since, string? outputPath, bool redact, string? historyPath, CancellationToken cancellationToken)
    {
        if (PlatformServices.CreateEventLogProvider() is not { } eventLog)
        {
            await Console.Error.WriteLineAsync("Reports need event collection, which is not implemented on this platform yet.");
            return 1;
        }

        var generatedAt = DateTimeOffset.Now;
        using var store = HistoryStore.Open(historyPath ?? HistoryStore.DefaultPath);

        var configurationTask = PlatformServices.CreateConfigurationProvider().GetSnapshotAsync(cancellationToken);
        var (_, sources) = await HistorySync.SyncAsync(store, eventLog, cancellationToken);
        var configuration = await configurationTask;
        store.SaveSnapshotIfChanged(configuration);

        var events = store.GetEvents(since);
        var analysis = EventAnalyzer.Analyze(events);
        var findings = FindingReview.Review(analysis, events, store.GetResolutions());
        var collection = new EventCollectionResult(since, events, sources);

        var report = ReportBuilder.Build(configuration, collection, analysis, findings, store.GetNotes(), ToolVersion(), generatedAt, redact);
        var json = JsonOutput.Serialize(report);
        if (redact)
        {
            json = ReportRedactor.Redact(json, IdentifyingNames());
        }

        var path = Path.GetFullPath(outputPath
            ?? string.Create(CultureInfo.InvariantCulture, $"systemtrace-report-{generatedAt:yyyyMMdd-HHmmss}.json"));
        await File.WriteAllTextAsync(path, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), cancellationToken);

        var unread = sources.Count(s => s.Status != EventSourceStatus.Read);
        var recurred = findings.Count(f => f.State == FindingState.Recurred);
        Console.WriteLine($"Wrote {path} ({json.Length / 1024.0:F0} KB)");
        Console.WriteLine($"  {report.Crashes.Count} crash/shutdown incident(s), {report.CrashSignatures.Count} stop-code signature(s), {report.RecurringEvents.Count} recurring event group(s)");
        if (recurred > 0)
        {
            Console.WriteLine($"  {recurred} resolved finding(s) have RECURRED since being resolved.");
        }

        if (unread > 0)
        {
            Console.WriteLine($"  {unread} log(s) could not be read; the report lists which and why.");
        }

        Console.WriteLine(redact
            ? "  Machine and user names were replaced with [redacted]. Other identifiers in log messages may remain."
            : "  Contains your machine name, user name and file paths. Use --redact before sharing it publicly.");
        return 0;
    }

    private static IEnumerable<string?> IdentifyingNames() =>
    [
        Environment.MachineName,
        Environment.UserName,
        // The profile folder can differ from the account name (e.g. a renamed account).
        Path.GetFileName(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)),
    ];

    private static string ToolVersion() =>
        typeof(ReportCommand).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? "unknown";
}
