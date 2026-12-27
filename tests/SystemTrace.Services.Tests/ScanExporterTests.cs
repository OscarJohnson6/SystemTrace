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
    public async Task UserAndEarlierMachineNamesAreHiddenOnlyWhenAsked(bool redact)
    {
        var at = new DateTimeOffset(2026, 12, 21, 9, 0, 0, TimeSpan.Zero);
        var userPath = $@"C:\Users\{Environment.UserName}\AppData\tool.exe";
        var item = new InventoryItem(InventoryCategory.Startup, "tool", "Tool on OLD-PC-NAME", null, null, null, userPath, null, null);
        var scan = new InventoryComparison(new SnapshotEntry(1, at), new InventorySnapshot(at, "Windows 11", [item], []), null, []);
        var folder = Directory.CreateTempSubdirectory("systemtrace-scan-test-");
        var file = Path.Combine(folder.FullName, "scan.json");
        try
        {
            using var store = HistoryStore.Open(Path.Combine(folder.FullName, "history.db"));
            store.SaveSnapshotIfChanged(new ConfigurationSnapshot(
                new SystemInfo("OLD-PC-NAME", null, new OperatingSystemInfo("Windows", "Windows 11", null, "10.0", "X64"), new CpuInfo("CPU", 8), new MemoryInfo(1), at),
                null,
                [],
                []));
            await ScanExporter.ExportAsync(store, scan, file, redact);

            using var json = JsonDocument.Parse(await File.ReadAllTextAsync(file));
            var writtenItem = json.RootElement.GetProperty("snapshot").GetProperty("items")[0];
            var written = writtenItem.GetProperty("path").GetString();
            Assert.Equal(redact ? $@"C:\Users\{ReportRedactor.Placeholder}\AppData\tool.exe" : userPath, written);

            // The file explains itself: which app, whether details are hidden, and which hardware.
            Assert.Equal("systemtrace-scan", json.RootElement.GetProperty("kind").GetString());
            Assert.Equal(redact, json.RootElement.GetProperty("redacted").GetBoolean());
            Assert.Equal("CPU", json.RootElement.GetProperty("hardware").GetProperty("cpu").GetString());

            // The PC's earlier name, which only the history still knows.
            Assert.Equal(redact ? $"Tool on {ReportRedactor.Placeholder}" : "Tool on OLD-PC-NAME", writtenItem.GetProperty("name").GetString());
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}
