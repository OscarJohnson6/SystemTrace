using SystemTrace.Core.Reporting;
using SystemTrace.Core;
using SystemTrace.Services;
using SystemTrace.Storage;

namespace SystemTrace.Cli;

/// <summary>Writes the self-contained JSON report; the work is done by <see cref="ReportExporter"/>, shared with the desktop app.</summary>
internal static class ReportCommand
{
    public static async Task<int> RunAsync(
        DateTimeOffset? since, string? outputPath, bool redact, string? historyPath, CancellationToken cancellationToken)
    {
        using var store = History.OpenToUpdate(historyPath);
        var path = outputPath ?? ReportExporter.DefaultFileName(DateTimeOffset.Now);
        if (await ReportExporter.ExportAsync(store, since, null, path, redact, cancellationToken) is not { } result)
        {
            await Console.Error.WriteLineAsync("Reports need event collection, which is not implemented on this platform yet.");
            return 1;
        }

        var report = result.Report;
        Console.WriteLine($"Wrote {result.Path} ({ByteSize.Text(result.Bytes)})");
        Console.WriteLine($"  {report.Crashes.Count} crash/shutdown incident(s), {report.CrashSignatures.Count} stop-code signature(s), {report.RecurringEvents.Count} recurring event group(s)");
        if (result.Recurred > 0)
        {
            Console.WriteLine($"  {result.Recurred} resolved finding(s) have RECURRED since being resolved.");
        }

        if (result.UnreadSources > 0)
        {
            Console.WriteLine($"  {result.UnreadSources} log(s) could not be read; the report lists which and why.");
        }

        Console.WriteLine(redact
            ? $"  {ReportRedactor.Hidden} were replaced with {ReportRedactor.Placeholder}. Hardware models and installed programs remain."
            : "  Contains your machine name, user name and file paths. Leave out --include-personal before sharing it publicly.");
        return 0;
    }
}
