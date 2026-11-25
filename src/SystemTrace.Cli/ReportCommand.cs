using System.Globalization;
using System.Reflection;
using System.Text;
using SystemTrace.Core.Analysis;
using SystemTrace.Core.Reporting;

namespace SystemTrace.Cli;

/// <summary>Runs every collector once and writes a single self-contained JSON report.</summary>
internal static class ReportCommand
{
    public static async Task<int> RunAsync(DateTimeOffset? since, string? outputPath, bool redact, CancellationToken cancellationToken)
    {
        if (PlatformServices.CreateEventLogProvider() is not { } eventLog)
        {
            await Console.Error.WriteLineAsync("Reports need event collection, which is not implemented on this platform yet.");
            return 1;
        }

        var generatedAt = DateTimeOffset.Now;
        var configurationTask = PlatformServices.CreateConfigurationProvider().GetSnapshotAsync(cancellationToken);
        var eventsTask = eventLog.CollectAsync(since, cancellationToken);
        var configuration = await configurationTask;
        var events = await eventsTask;
        var analysis = EventAnalyzer.Analyze(events.Events);

        var report = ReportBuilder.Build(configuration, events, analysis, ToolVersion(), generatedAt, redact);
        var json = JsonOutput.Serialize(report);
        if (redact)
        {
            json = ReportRedactor.Redact(json, IdentifyingNames());
        }

        var path = Path.GetFullPath(outputPath
            ?? string.Create(CultureInfo.InvariantCulture, $"systemtrace-report-{generatedAt:yyyyMMdd-HHmmss}.json"));
        await File.WriteAllTextAsync(path, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), cancellationToken);

        var unread = events.Sources.Count(s => s.Status != Core.Models.EventSourceStatus.Read);
        Console.WriteLine($"Wrote {path} ({json.Length / 1024.0:F0} KB)");
        Console.WriteLine($"  {report.Crashes.Count} crash/shutdown incident(s), {report.CrashSignatures.Count} stop-code signature(s), {report.RecurringEvents.Count} recurring event group(s)");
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
