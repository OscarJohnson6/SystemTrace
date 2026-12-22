using System.Text.Json;
using SystemTrace.Core.Models;
using SystemTrace.Core.Reporting;
using SystemTrace.Storage;

namespace SystemTrace.Services.Tests;

public class ScanExporterTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UserNameInPathsIsHiddenOnlyWhenAsked(bool redact)
    {
        var at = new DateTimeOffset(2026, 12, 21, 9, 0, 0, TimeSpan.Zero);
        var userPath = $@"C:\Users\{Environment.UserName}\AppData\tool.exe";
        var item = new InventoryItem(InventoryCategory.Startup, "tool", "Tool", null, null, null, userPath, null, null);
        var scan = new InventoryComparison(new SnapshotEntry(1, at), new InventorySnapshot(at, "Windows 11", [item], []), null, []);
        var file = Path.Combine(Path.GetTempPath(), $"systemtrace-scan-test-{Guid.NewGuid():N}.json");
        try
        {
            await ScanExporter.ExportAsync(scan, file, redact);

            using var json = JsonDocument.Parse(await File.ReadAllTextAsync(file));
            var written = json.RootElement.GetProperty("snapshot").GetProperty("items")[0].GetProperty("path").GetString();
            Assert.Equal(redact ? $@"C:\Users\{ReportRedactor.Placeholder}\AppData\tool.exe" : userPath, written);
        }
        finally
        {
            File.Delete(file);
        }
    }
}
