using SystemTrace.Core.Models;

namespace SystemTrace.Linux.Tests;

public class MetricParsersTests
{
    [Fact]
    public void CpuTimesCountIoWaitAsIdleAndIgnoreOtherLines()
    {
        // user nice system idle iowait irq softirq steal guest guest_nice
        var times = MetricParsers.ParseCpuTimes("cpu  100 0 50 800 40 0 10 0 30 0\ncpu0 1 1 1 1 1 1 1 1 0 0\nintr 12345\n");

        Assert.Equal(new CpuTimes(160, 1000), times["cpu"]);
        Assert.Equal(2, times.Count);
    }

    [Theory]
    [InlineData("cpu  100 0 50\n")]
    [InlineData("cpu  a b c d e f g h\n")]
    [InlineData("cpu  -5 0 50 800 40 0 10 0\n")]
    [InlineData("")]
    public void MalformedCpuLinesAreLeftOut(string contents) =>
        Assert.Empty(MetricParsers.ParseCpuTimes(contents));

    [Fact]
    public void CpuPercentIsTheBusyShareBetweenReadings()
    {
        Assert.Equal(25, MetricParsers.CpuPercent(new(100, 1000), new(150, 1200)));
        Assert.Null(MetricParsers.CpuPercent(new(100, 1000), new(100, 1000)));
        Assert.Null(MetricParsers.CpuPercent(new(100, 1000), new(50, 1200)));
    }

    [Fact]
    public void MemoryNeedsBothNumbers()
    {
        Assert.Equal((1024000UL, 512000UL), MetricParsers.ParseMemory("MemTotal:  1000 kB\nMemFree: 1 kB\nMemAvailable:  500 kB\n"));
        Assert.Null(MetricParsers.ParseMemory("MemTotal:  1000 kB\n"));
    }

    [Theory]
    [InlineData("MemTotal: banana kB\nMemAvailable: 500 kB\n")]
    [InlineData("MemTotal: 1000 kB\nMemAvailable: 99999999 kB\n")]
    [InlineData("MemTotal: 0 kB\nMemAvailable: 0 kB\n")]
    [InlineData("MemTotal: 1000\nMemAvailable: 500\n")]
    public void ImpossibleMemoryIsLeftOut(string contents) =>
        Assert.Null(MetricParsers.ParseMemory(contents));

    [Fact]
    public void ContainerMemoryUsesItsLimitAndCountsFileCacheAsAvailable()
    {
        Assert.Equal((1000UL, 500UL), MetricParsers.ParseCgroupMemory("1000\n", "700\n", "anon 400\ninactive_file 200\n"));
        Assert.Null(MetricParsers.ParseCgroupMemory("max\n", "700\n", null));
        Assert.Null(MetricParsers.ParseCgroupMemory(null, null, null));
    }

    [Fact]
    public void CountersMatchTheWholeName()
    {
        const string events = "low 0\noom 3\noom_kill 1\noom_group_kill 0\n";

        Assert.Equal(1UL, MetricParsers.FindCounter(events, "oom_kill"));
        Assert.Null(MetricParsers.FindCounter(events, "kill"));
    }

    [Fact]
    public void DiskRatesCompareTwoReadings()
    {
        var before = MetricParsers.ParseDisks("   8       0 sda 100 0 800 200 100 0 800 300 0 400 500\n")["sda"];
        var after = MetricParsers.ParseDisks("   8       0 sda 150 0 900 300 150 0 900 400 0 900 700\n")["sda"];

        Assert.Equal(new DiskCounters(200, 500, 400), before);
        Assert.Equal(50, MetricParsers.DiskActivePercent(before, after, TimeSpan.FromSeconds(1)));
        Assert.Equal(2, MetricParsers.DiskLatencyMs(before, after));
        Assert.Null(MetricParsers.DiskLatencyMs(after, after));
    }

    [Fact]
    public void CutOffDiskLinesAreLeftOut() =>
        Assert.Empty(MetricParsers.ParseDisks("   8       0 sda 12 garbage\n   8      16 sdb\n"));

    [Fact]
    public void ProcessNamesMayContainSpacesAndParentheses()
    {
        var process = MetricParsers.ParseProcess("42 (my (odd) app) S 1 42 42 0 -1 4194304 10 0 0 0 70 30 0 0 20 0 1 0 5555 1000 200\n");

        Assert.Equal(new ProcessTimes("my (odd) app", 100, 5555), process);
        Assert.Null(MetricParsers.ParseProcess("42 (cut off) S 1 42"));
    }

    [Fact]
    public void NamedDisksGetReadableLabels()
    {
        Assert.Equal("Disk nvme0n1 active", MetricNames.Describe(MetricNames.DiskActive("nvme0n1")).Label);
        Assert.Equal("ms", MetricNames.Describe(MetricNames.DiskLatency("sda")).Unit);
        Assert.False(MetricNames.Describe(MetricNames.DiskLatency("sda")).IsPercent);
    }
}
