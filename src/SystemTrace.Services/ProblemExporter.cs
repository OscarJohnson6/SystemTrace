using System.Globalization;
using SystemTrace.Core.Models;
using SystemTrace.Core.Reporting;
using SystemTrace.Storage;

namespace SystemTrace.Services;

/// <summary>Writes the problems list as a small file for someone helping: what's wrong in words, without the log records behind it.</summary>
public static class ProblemExporter
{
    public const int SchemaVersion = 1;

    public static string DefaultFileName(DateTimeOffset at) =>
        string.Create(CultureInfo.InvariantCulture, $"systemtrace-problems-{at:yyyyMMdd-HHmmss}.json");

    /// <param name="redact">Hide personal details; see <see cref="ReportRedactor"/>.</param>
    /// <returns>The full path of the file written.</returns>
    public static async Task<string> ExportAsync(
        HistoryStore store, ProblemReview review, DateTimeOffset? since, DateTimeOffset? until, string path, bool redact, CancellationToken cancellationToken = default)
    {
        var now = DateTimeOffset.Now;
        var export = new ProblemExport(
            SchemaVersion,
            "systemtrace-problems",
            now,
            ReportExporter.ToolVersion(),
            redact,
            Definitions,
            new ReportWindow(since, until ?? now),
            RecordingExporter.HardwareAt(store, now) is { } hardware ? RecordingExporter.DescribeHardware(hardware) : null,
            review);
        return (await ExportFile.WriteAsync(export, path, store, redact, cancellationToken)).Path;
    }

    private static readonly IReadOnlyDictionary<string, string> Definitions = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["review.problems"] = "What SystemTrace suggests looking at, most important first. The wording is general advice, not a diagnosis.",
        ["review.problems.crashes.code"] = "Windows' stop code; null when Windows recorded none.",
        ["review.problems.crashes.installedBefore"] = "What first appeared on the PC in the week before. A lead, not proof. If weekCovered is false, the history starts less than a week before and the list may be incomplete.",
        ["review.problems.cameBack"] = "Set when the user marked it as fixed and it happened again.",
        ["review.questions"] = "Heavy use or new startup programs that only the user can judge. Not counted as problems.",
        ["review.settled"] = "What the user marked as fixed, or as harmless or normal (kind Ignored).",
    };
}

public sealed record ProblemExport(
    int SchemaVersion,
    string Kind,
    DateTimeOffset GeneratedAt,
    string ToolVersion,
    bool Redacted,
    IReadOnlyDictionary<string, string> Definitions,
    ReportWindow Window,
    ExportedHardware? Hardware,
    ProblemReview Review);
