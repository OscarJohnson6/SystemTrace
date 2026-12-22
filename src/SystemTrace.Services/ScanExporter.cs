using SystemTrace.Storage;

namespace SystemTrace.Services;

/// <summary>Writes a saved scan, with its differences from the scan before, as JSON. Shared by the app and the CLI.</summary>
public static class ScanExporter
{
    /// <param name="redact">Hide personal details, such as the user name in C:\Users\name\....</param>
    /// <returns>The full path of the file written.</returns>
    public static async Task<string> ExportAsync(
        HistoryStore store, InventoryComparison scan, string path, bool redact, CancellationToken cancellationToken = default) =>
        (await ExportFile.WriteAsync(scan, path, store, redact, cancellationToken)).Path;
}
