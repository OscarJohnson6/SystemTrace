using SystemTrace.Core.Analysis;
using SystemTrace.Core.Models;

namespace SystemTrace.Core.Tests;

public class RecordingAnalysisTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 24, 20, 37, 0, TimeSpan.FromHours(-6));
    private static readonly TimeSpan Second = TimeSpan.FromSeconds(1);

    [Fact]
    public void SummaryReportsMinAverageMaxAndWhenThePeakHappened()
    {
        var samples = Cpu(10, 95, 50, 92, 3);

        var cpu = Assert.Single(RecordingAnalysis.Summarize(samples, Second));

        Assert.Equal("CPU total", cpu.Display.Label);
        Assert.Equal(3, cpu.Min);
        Assert.Equal(50, cpu.Average);
        Assert.Equal(95, cpu.Max);
        Assert.Equal(Start.AddSeconds(1), cpu.MaxAt);
        Assert.Equal(3, cpu.Last);
        Assert.Equal(TimeSpan.FromSeconds(2), cpu.TimeAtOrAboveHigh);
    }

    [Fact]
    public void BytesAreShownInGiBAndHaveNoHighThreshold()
    {
        var samples = new[] { Sample(0, (MetricNames.GpuDedicatedMemory, 7.5 * 1024 * 1024 * 1024)) };

        var vram = Assert.Single(RecordingAnalysis.Summarize(samples, Second));

        Assert.Equal("GiB", vram.Display.Unit);
        Assert.Equal(7.5, vram.Max, precision: 6);
        Assert.Equal(TimeSpan.Zero, vram.TimeAtOrAboveHigh);
    }

    [Fact]
    public void SummariesAreOrderedCpuMemoryGpuThenDisks()
    {
        var samples = new[]
        {
            Sample(0,
                (MetricNames.DiskActive("1"), 5), (MetricNames.GpuUtilization, 5), (MetricNames.DiskActive("0"), 5),
                (MetricNames.MemoryUsed, 5), (MetricNames.CpuTotal, 5), (MetricNames.DiskLatency("0"), 5)),
        };

        var labels = RecordingAnalysis.Summarize(samples, Second).Select(s => s.Display.Label);

        Assert.Equal(["CPU total", "Memory in use", "GPU", "Disk 0 active", "Disk 0 response time", "Disk 1 active"], labels);
    }

    [Fact]
    public void DownsamplingKeepsShortSpikes()
    {
        var values = Enumerable.Repeat(5.0, 1000).ToArray();
        values[537] = 100;

        var reduced = RecordingAnalysis.Downsample(values, 100);

        Assert.Equal(100, reduced.Count);
        Assert.Equal(100, reduced.Max());
        Assert.Equal(99, reduced.Count(v => v == 5));
    }

    [Fact]
    public void SeriesMarksMissingValuesAsGaps()
    {
        var samples = new[] { Sample(0, (MetricNames.CpuTotal, 10)), Sample(1), Sample(2, (MetricNames.CpuTotal, 30)) };

        var series = RecordingAnalysis.Series(samples, MetricNames.CpuTotal);

        Assert.Equal(10, series[0]);
        Assert.True(double.IsNaN(series[1]));
        Assert.Equal(30, series[2]);
    }

    [Fact]
    public void CrashContextIsTheLastFiveMinutesBeforeARecordingThatEndedUnexpectedly()
    {
        // Recording from 20:37 for 10 minutes, never stopped; Windows records the crash at the next boot 3 minutes later.
        var samples = Enumerable.Range(0, 600).Select(i => Sample(i, (MetricNames.CpuTotal, i))).ToList();
        var sessions = new[] { new RecordingSession(1, Start, null, Second, 600) };
        var detectedAt = Start.AddSeconds(599).AddMinutes(3);

        var context = CrashContext.Find(detectedAt, samples, sessions);

        Assert.NotNull(context);
        Assert.True(context.EndedUnexpectedly);
        Assert.Equal(Start.AddSeconds(599), context.LastSampleAt);
        Assert.Equal(TimeSpan.FromMinutes(3), context.GapBeforeDetection);
        Assert.Equal(301, context.Samples.Count);
    }

    [Fact]
    public void ARecordingThatStoppedNormallyIsNotPresentedAsCrashEvidence()
    {
        var samples = Enumerable.Range(0, 60).Select(i => Sample(i, (MetricNames.CpuTotal, 1))).ToList();
        var sessions = new[] { new RecordingSession(1, Start, Start.AddSeconds(60), Second, 60) };

        var context = CrashContext.Find(Start.AddMinutes(10), samples, sessions);

        Assert.NotNull(context);
        Assert.False(context.EndedUnexpectedly);
    }

    [Fact]
    public void ARecordingLongBeforeTheCrashIsUnrelated()
    {
        var samples = new[] { Sample(0, (MetricNames.CpuTotal, 1)) };

        Assert.Null(CrashContext.Find(Start.AddHours(2), samples, []));
        Assert.Null(CrashContext.Find(Start.AddMinutes(1), [], []));
    }

    private static List<MetricSample> Cpu(params double[] values) =>
        values.Select((v, i) => Sample(i, (MetricNames.CpuTotal, v))).ToList();

    private static MetricSample Sample(int second, params (string Metric, double Value)[] values) =>
        new(Start.AddSeconds(second), values.ToDictionary(v => v.Metric, v => v.Value));
}
