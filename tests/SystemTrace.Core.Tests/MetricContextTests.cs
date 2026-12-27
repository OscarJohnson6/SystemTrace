using SystemTrace.Core.Analysis;
using SystemTrace.Core.Models;

namespace SystemTrace.Core.Tests;

/// <summary>Uses an example PC: 20 logical processors, 64 GB RAM, an 8 GB RTX 4060, two disks.</summary>
public class MetricContextTests
{
    private static readonly DateTimeOffset At = new(2026, 11, 24, 20, 44, 14, TimeSpan.FromHours(-6));
    private const double GiB = 1024.0 * 1024 * 1024;

    private static readonly ConfigurationSnapshot Hardware = new(
        new SystemInfo("PC", null, new OperatingSystemInfo("Windows", null, null, "10.0", "X64"), new CpuInfo("i7-12700", 20), new MemoryInfo((ulong)(64 * GiB)), At),
        null,
        [],
        [new GpuInfo("NVIDIA GeForce RTX 4060", "32.0.16.2101", "621.01", null) { DedicatedMemoryBytes = (ulong)(8 * GiB) }])
    {
        Disks = [new DiskInfo(0, "Example HDD 4TB", null, ["D:"]), new DiskInfo(1, "Example SSD 4TB", null, ["C:"])],
    };

    [Fact]
    public void DisksAreNamedByDriveLetterAndModel()
    {
        var active = MetricContext.Describe(Summary(MetricNames.DiskActive("1"), 0, 100), Hardware);
        var latency = MetricContext.Describe(Summary(MetricNames.DiskLatency("0"), 0, 153.9), Hardware);

        Assert.Equal("Disk 1 (C:) active Example SSD 4TB", active.Label);
        Assert.Equal("Disk 0 (D:) response time Example HDD 4TB", latency.Label);
    }

    [Fact]
    public void CpuLabelsIncludeTheProcessorCount()
    {
        Assert.Equal("CPU total (20 logical processors)", MetricContext.Describe(Summary(MetricNames.CpuTotal, 1, 84), Hardware).Label);
        Assert.Equal("Busiest CPU core (of 20)", MetricContext.Describe(Summary(MetricNames.CpuBusiestCore, 5, 100), Hardware).Label);
    }

    [Fact]
    public void VramRangeIsGivenOutOfTheCardsTotalWhichIsAlsoTheChartScale()
    {
        var vram = MetricContext.Describe(Summary(MetricNames.GpuDedicatedMemory, 1.1 * GiB, 7.7 * GiB), Hardware);

        Assert.Equal(8.0, vram.Total);
        Assert.StartsWith("range 1.1 GiB–7.7 GiB of 8.0 GiB,", vram.Stats, StringComparison.Ordinal);
    }

    [Fact]
    public void VramIsLeftOutOnlyWhenNoGpuHasMemoryOfItsOwn()
    {
        var unused = Summary(MetricNames.GpuDedicatedMemory, 0, 0);
        var integrated = Hardware with { Gpus = [new GpuInfo("Integrated graphics", null, null, null)] };

        Assert.False(MetricContext.Applies(unused, integrated));
        Assert.True(MetricContext.Applies(unused, Hardware)); // An idle card is still a card.
        Assert.True(MetricContext.Applies(unused, null)); // Unknown hardware: show what was measured.
        Assert.True(MetricContext.Applies(Summary(MetricNames.GpuDedicatedMemory, 0, 0.1 * GiB), integrated));
        Assert.True(MetricContext.Applies(Summary(MetricNames.GpuSharedMemory, 0, 0), integrated));
    }

    [Fact]
    public void MemoryPercentagesAreAlsoGivenInGiBOfInstalledRam()
    {
        var memory = MetricContext.Describe(Summary(MetricNames.MemoryUsed, 30, 50), Hardware);

        Assert.StartsWith("range (19.2–32.0 GiB in use) of 64.0 GiB, average 40.0%, peak at ", memory.Stats, StringComparison.Ordinal);
    }

    [Fact]
    public void WithoutASnapshotLabelsStayPlain()
    {
        var disk = MetricContext.Describe(Summary(MetricNames.DiskActive("1"), 0, 100), null);

        Assert.Equal("Disk 1 active", disk.Label);
        Assert.Null(disk.Total);
    }

    // Values are given in stored units (bytes, percent); Summarize converts them to display units.
    private static MetricSummary Summary(string metric, double min, double max)
    {
        var samples = new[]
        {
            new MetricSample(At.AddSeconds(-1), new Dictionary<string, double> { [metric] = min }),
            new MetricSample(At, new Dictionary<string, double> { [metric] = max }),
        };
        return Assert.Single(RecordingAnalysis.Summarize(samples, TimeSpan.FromSeconds(1)));
    }
}
