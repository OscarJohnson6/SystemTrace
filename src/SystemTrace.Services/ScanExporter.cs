using SystemTrace.Core.Models;
using SystemTrace.Core.Reporting;
using SystemTrace.Storage;

namespace SystemTrace.Services;

/// <summary>
/// Writes a saved scan, with its differences from the scan before, as a self-contained JSON file: it names the hardware
/// and explains its own fields, so it can be understood away from the PC it came from. Shared by the app and the CLI.
/// </summary>
public static class ScanExporter
{
    public const int SchemaVersion = 2;

    /// <param name="redact">Hide personal details, such as the user name in C:\Users\name\....; see <see cref="ReportRedactor"/>.</param>
    /// <returns>The full path of the file written.</returns>
    public static async Task<string> ExportAsync(
        HistoryStore store, InventoryComparison scan, string path, bool redact, CancellationToken cancellationToken = default)
    {
        var export = new ScanExport(
            SchemaVersion,
            "systemtrace-scan",
            DateTimeOffset.Now,
            ReportExporter.ToolVersion(),
            redact,
            Definitions,
            RecordingExporter.HardwareAt(store, scan.Entry.TakenAt) is { } hardware ? RecordingExporter.DescribeHardware(hardware) : null,
            scan.Entry,
            scan.Snapshot,
            scan.Previous,
            scan.Differences);
        return (await ExportFile.WriteAsync(export, path, store, redact, cancellationToken, omitNulls: true)).Path;
    }

    private static readonly IReadOnlyDictionary<string, string> Definitions = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["hardware"] = "From the configuration saved last before the scan, or the first one after it; left out if none was ever saved.",
        ["snapshot.items"] = "Everything found by the scan. A field that is left out couldn't be read or doesn't apply; it doesn't mean zero or none.",
        ["snapshot.items.version"] = "The file's or product's version. For graphics drivers this is Windows' number, not the maker's marketing version.",
        ["snapshot.items.date"] = "Install date of a program or file date of a driver, as the system reports it. For a Linux package, when it was installed or last updated.",
        ["snapshot.items.setting"] = "How a driver, service or startup entry is set to start. Disabled means it's installed but can't start.",
        ["snapshot.items.state"] = "Whether it was running at that moment. Stopped is normal: many only start when needed. On Linux only loaded drivers are listed.",
        ["snapshot.problems"] = "Parts of the scan that failed.",
        ["previous"] = "The scan this one is compared with; left out for the first scan, which has nothing to compare.",
        ["differences"] = "What was added, removed or changed (version or setting) since the previous scan. State isn't compared. A change shortly before a crash is a lead, not proof.",
    };
}

public sealed record ScanExport(
    int SchemaVersion,
    string Kind,
    DateTimeOffset GeneratedAt,
    string ToolVersion,
    bool Redacted,
    IReadOnlyDictionary<string, string> Definitions,
    ExportedHardware? Hardware,
    SnapshotEntry Entry,
    InventorySnapshot Snapshot,
    SnapshotEntry? Previous,
    IReadOnlyList<InventoryDifference> Differences);
