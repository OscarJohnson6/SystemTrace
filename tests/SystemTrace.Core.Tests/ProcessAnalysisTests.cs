using SystemTrace.Core.Analysis;
using SystemTrace.Core.Models;

namespace SystemTrace.Core.Tests;

public class ProcessAnalysisTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 10, 15, 0, 0, TimeSpan.FromHours(-6));
    private const long MiB = 1024 * 1024;

    [Fact]
    public void ProgramsBusyInAnyOneMeasureAreKeptAndIdleOnesAreNot()
    {
        var all = new[]
        {
            Usage("game", cpu: 30, memory: 4000),
            Usage("llama-server", cpu: 2, memory: 100) with { GpuPercent = 95, GpuDedicatedBytes = 7000 * MiB },
            Usage("backup", cpu: 0, memory: 50, disk: 80_000_000),
            Usage("idle-helper", cpu: 0, memory: 1),
        };

        Assert.Contains(ProcessAnalysis.Busiest([.. all, new ProcessUsage("own", 1, 0, 0, 0)], perMeasure: 1, alwaysKeep: "OWN"), p => p.Name == "own");
        var kept = ProcessAnalysis.Busiest(all, perMeasure: 1);

        Assert.Equal(["game", "llama-server", "backup"], kept.Select(p => p.Name));
    }

    [Fact]
    public void DiskUseThatCouldNotBeReadStaysUnknownInsteadOfZero()
    {
        var samples = new[] { new ProcessSample(Start, [Usage("other-users-app", cpu: 5, memory: 10) with { DiskBytesPerSecond = null }, Usage("quiet", cpu: 1, memory: 10)]) };

        var summaries = ProcessAnalysis.Summarize(samples);

        Assert.Null(summaries[0].AverageDiskBytesPerSecond);
        Assert.Equal(0, summaries[1].AverageDiskBytesPerSecond);
    }

    [Fact]
    public void SummaryAveragesOverEveryReadingAndFindsPeaks()
    {
        var samples = new[]
        {
            new ProcessSample(Start, [Usage("game", cpu: 20, memory: 3000) with { GpuPercent = 50, GpuDedicatedBytes = 4000 * MiB }]),
            new ProcessSample(Start.AddSeconds(5), [Usage("game", cpu: 40, memory: 3500) with { GpuPercent = 90, GpuDedicatedBytes = 6000 * MiB }]),
            new ProcessSample(Start.AddSeconds(10), [Usage("browser", cpu: 3, memory: 800)]), // The game wasn't among the busiest.
        };

        var game = ProcessAnalysis.Summarize(samples)[0];

        Assert.Equal("game", game.Name);
        Assert.Equal(2, game.SeenIn);
        Assert.Equal(20, game.AverageCpuPercent);             // (20 + 40 + 0) / 3
        Assert.Equal(40, game.PeakCpuPercent);
        Assert.Equal(Start.AddSeconds(5), game.PeakCpuAt);
        Assert.Equal(3500 * MiB, game.PeakPrivateBytes);
        Assert.Equal(90, game.PeakGpuPercent);
        Assert.Equal(6000 * MiB, game.PeakGpuDedicatedBytes);
    }

    private static ProcessUsage Usage(string name, double cpu, long memory, double disk = 0) =>
        new(name, 1, cpu, memory * MiB, disk);
}
