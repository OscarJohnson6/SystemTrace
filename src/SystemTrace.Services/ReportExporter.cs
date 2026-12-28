using System.Globalization;
using System.Reflection;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using SystemTrace.Core.Models;
using SystemTrace.Core.Reporting;
using SystemTrace.Storage;

namespace SystemTrace.Services;

/// <param name="Path">The file written.</param>
/// <param name="UnreadSources">Logs that couldn't be read; the report lists which and why.</param>
public sealed record ExportResult(string Path, long Bytes, DiagnosticReport Report, int UnreadSources, int Recurred);

/// <summary>
/// Writes the self-contained JSON report. Shared by the CLI's "report" command and the desktop app's
/// Export button, so both produce the same file for the same window.
/// </summary>
public static class ReportExporter
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        // Enums as names ("KernelCrash"), so exports stay readable and stable if enum order changes.
        Converters = { new JsonStringEnumConverter() },
        // The default encoder escapes characters like < > & ' as < etc. for safe embedding in
        // HTML. Reports are standalone files meant to be read, so keep log messages legible.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly JsonSerializerOptions WithoutNulls = new(Options) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    /// <summary>For files with hundreds of rows, where most rows lack most fields. The file's definitions must say so.</summary>
    internal static string SerializeWithoutNulls<T>(T value) => JsonSerializer.Serialize(value, WithoutNulls);

    public static string DefaultFileName(DateTimeOffset at) =>
        string.Create(CultureInfo.InvariantCulture, $"systemtrace-report-{at:yyyyMMdd-HHmmss}.json");

    /// <summary>The JSON format used for reports and the CLI's --json output.</summary>
    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

    /// <param name="since">Start of the window; null for all history.</param>
    /// <param name="until">End of the window; null for now.</param>
    /// <param name="redact">Replace the machine name and user name everywhere, including file paths.</param>
    /// <returns>Null where event collection isn't implemented for this platform.</returns>
    public static async Task<ExportResult?> ExportAsync(
        HistoryStore store, DateTimeOffset? since, DateTimeOffset? until, string path, bool redact, CancellationToken cancellationToken = default)
    {
        var generatedAt = DateTimeOffset.Now;
        var configurationTask = PlatformServices.CreateConfigurationProvider().GetSnapshotAsync(cancellationToken);
        if (await EventOverviewLoader.LoadAsync(store, since, until, cancellationToken) is not { } overview)
        {
            return null;
        }

        var configuration = await configurationTask;
        store.SaveSnapshotIfChanged(configuration);

        var collection = new EventCollectionResult(since, overview.Events, overview.Sources);
        var report = ReportBuilder.Build(
            configuration, collection, overview.Analysis, overview.Findings, store.GetNotes(), ToolVersion(), generatedAt, redact);

        // Dump analyses for this window: dumps a crash in the window names, or files written within it.
        var dumpNames = overview.Analysis.Crashes
            .Select(c => c.DumpPath?.Split('\\', '/')[^1])
            .OfType<string>()
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var (drivers, dumps) = ReportChanges.ShareDrivers(store.GetDumpAnalyses()
            .Where(a => dumpNames.Contains(a.FileName) || ((since is null || a.Modified >= since) && (until is null || a.Modified <= until)))
            .ToList());
        report = report with
        {
            LogCoverage = overview.Coverage,
            Changes = ReportChanges.Notable(overview.Changes),
            RoutineChanges = ReportChanges.Routine(overview.Changes),
            DriversInEveryDump = drivers,
            CrashDumps = dumps,
        };

        var file = await ExportFile.WriteAsync(report, path, store, redact, cancellationToken);
        return new ExportResult(
            file.Path,
            file.Bytes,
            report,
            overview.Sources.Count(s => s.Status != EventSourceStatus.Read),
            overview.Findings.Count(f => f.State == FindingState.Recurred));
    }

    internal static string ToolVersion() =>
        typeof(ReportExporter).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? "unknown";
}
