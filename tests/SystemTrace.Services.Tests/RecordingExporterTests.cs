using SystemTrace.Core.Models;

namespace SystemTrace.Services.Tests;

public class RecordingExporterTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 25, 7, 0, 0, TimeSpan.FromHours(-6));
    private const double GiB = 1024.0 * 1024 * 1024;

    [Fact]
    public void EverySampleBecomesARowInDisplayUnitsWithMissingValuesAsNull()
    {
        var session = new RecordingSession(7, Start, Start.AddSeconds(3), TimeSpan.FromSeconds(1), 3);
        var samples = new[]
        {
            Sample(0, (MetricNames.CpuTotal, 12.3456), (MetricNames.GpuDedicatedMemory, 2 * GiB)),
            Sample(1, (MetricNames.CpuTotal, 95)),
            Sample(2, (MetricNames.CpuTotal, 40), (MetricNames.GpuDedicatedMemory, 7.5 * GiB)),
        };
        var hardware = new ConfigurationSnapshot(
            new SystemInfo("PC", null, new OperatingSystemInfo("Windows", "Windows 11", null, "10.0", "X64"), new CpuInfo("CPU", 20), new MemoryInfo((ulong)(32 * GiB)), Start),
            null,
            [],
            [new GpuInfo("RTX", null, null, null) { DedicatedMemoryBytes = (ulong)(8 * GiB) }]);

        var export = RecordingExporter.Build(RecordingExportRequest.ForSession(session), samples, hardware, [], [], Start, "test");

        Assert.Equal([MetricNames.CpuTotal, MetricNames.GpuDedicatedMemory], export.Columns);
        Assert.Equal(3, export.Samples.Count);
        Assert.Equal([12.346, 2.0], export.Samples[0].Values);
        Assert.Equal([95.0, null], export.Samples[1].Values); // VRAM couldn't be read: null, not zero.

        var cpu = export.Metrics[0];
        Assert.Equal("CPU total (20 logical processors)", cpu.Label);
        Assert.Equal(95, cpu.Max);
        Assert.Equal(1, cpu.SecondsAtOrAboveHigh);

        var vram = export.Metrics[1];
        Assert.Equal("GiB", vram.Unit);
        Assert.Equal(8, vram.Total);
        Assert.Equal(20, export.Hardware!.LogicalProcessors);
        Assert.True(export.Recording!.StoppedCleanly);
        Assert.Null(export.Crash);
    }

    [Fact]
    public void VramOfAGpuWithoutMemoryOfItsOwnIsNotExported()
    {
        var samples = new[] { Sample(0, (MetricNames.CpuTotal, 10), (MetricNames.GpuDedicatedMemory, 0)) };
        var hardware = new ConfigurationSnapshot(
            new SystemInfo("PC", null, new OperatingSystemInfo("Windows", null, null, "10.0", "X64"), new CpuInfo("CPU", 20), new MemoryInfo(null), Start),
            null,
            [],
            [new GpuInfo("Integrated graphics", null, null, null)]);

        var export = RecordingExporter.Build(
            RecordingExportRequest.ForSession(new RecordingSession(1, Start, Start, TimeSpan.FromSeconds(1), 1)), samples, hardware, [], [], Start, "test");

        Assert.Equal([MetricNames.CpuTotal], export.Columns);
        Assert.Equal([10.0], export.Samples[0].Values);
    }

    [Fact]
    public void FileNameSaysWhichRecording()
    {
        var session = new RecordingSession(12, Start, null, TimeSpan.FromSeconds(1), 0);

        // The name uses local time, so the expected text depends on the time zone of the machine running the test.
        Assert.Equal($"systemtrace-recording-12-{Start.LocalDateTime:yyyyMMdd-HHmmss}.json", RecordingExporter.DefaultFileName(RecordingExportRequest.ForSession(session)));
    }

    private static MetricSample Sample(int second, params (string Metric, double Value)[] values) =>
        new(Start.AddSeconds(second), values.ToDictionary(v => v.Metric, v => v.Value));
}
