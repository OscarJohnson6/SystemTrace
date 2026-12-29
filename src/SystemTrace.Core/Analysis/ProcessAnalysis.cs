using SystemTrace.Core.Models;

namespace SystemTrace.Core.Analysis;

/// <summary>One program over a whole recording (or the minutes before a crash).</summary>
/// <param name="SeenIn">In how many process samples it was among the busiest programs.</param>
/// <param name="AverageCpuPercent">Over every process sample, counting 0 when it wasn't among the busiest.</param>
public sealed record ProcessSummary(
    string Name,
    int SeenIn,
    double AverageCpuPercent,
    double PeakCpuPercent,
    DateTimeOffset PeakCpuAt,
    long PeakPrivateBytes,
    double? AverageDiskBytesPerSecond,
    double? AverageGpuPercent,
    double? PeakGpuPercent,
    long? PeakGpuDedicatedBytes);

/// <summary>Choosing which programs to keep per sample, and summarizing them. Pure, so it's tested with made-up numbers.</summary>
public static class ProcessAnalysis
{
    /// <summary>How many programs to keep per measure; a program busy in any one measure is kept.</summary>
    public const int KeepPerMeasure = 8;

    /// <summary>
    /// The programs worth storing: the busiest few by CPU, by memory, by disk, by GPU and by VRAM. Hundreds of idle
    /// background processes would multiply the storage without telling anything.
    /// </summary>
    /// <param name="alwaysKeep">A program to keep however little it uses.</param>
    public static IReadOnlyList<ProcessUsage> Busiest(IReadOnlyList<ProcessUsage> all, int perMeasure = KeepPerMeasure, string? alwaysKeep = null)
    {
        IEnumerable<ProcessUsage> Top(Func<ProcessUsage, double> measure) =>
            all.Where(p => measure(p) > 0).OrderByDescending(measure).Take(perMeasure);

        return Top(p => p.CpuPercent)
            .Concat(Top(p => p.PrivateBytes))
            .Concat(Top(p => p.DiskBytesPerSecond ?? 0))
            .Concat(Top(p => p.GpuPercent ?? 0))
            .Concat(Top(p => p.GpuDedicatedBytes ?? 0))
            .Concat(all.Where(p => string.Equals(p.Name, alwaysKeep, StringComparison.OrdinalIgnoreCase)))
            .Distinct()
            .OrderByDescending(p => p.CpuPercent)
            .ToList();
    }

    /// <returns>One row per program, highest average CPU first.</returns>
    public static IReadOnlyList<ProcessSummary> Summarize(IReadOnlyList<ProcessSample> samples)
    {
        if (samples.Count == 0)
        {
            return [];
        }

        return samples
            .SelectMany(s => s.Processes.Select(p => (s.Timestamp, Usage: p)))
            .GroupBy(x => x.Usage.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var peakCpu = g.MaxBy(x => x.Usage.CpuPercent);
                var disk = g.Where(x => x.Usage.DiskBytesPerSecond is not null).Select(x => x.Usage.DiskBytesPerSecond!.Value).ToList();
                var gpu = g.Where(x => x.Usage.GpuPercent is not null).Select(x => x.Usage.GpuPercent!.Value).ToList();
                var vram = g.Where(x => x.Usage.GpuDedicatedBytes is not null).Select(x => x.Usage.GpuDedicatedBytes!.Value).ToList();
                return new ProcessSummary(
                    g.Key,
                    g.Count(),
                    g.Sum(x => x.Usage.CpuPercent) / samples.Count,
                    peakCpu.Usage.CpuPercent,
                    peakCpu.Timestamp,
                    g.Max(x => x.Usage.PrivateBytes),
                    disk.Count == 0 ? null : disk.Sum() / samples.Count,
                    gpu.Count == 0 ? null : gpu.Sum() / samples.Count,
                    gpu.Count == 0 ? null : gpu.Max(),
                    vram.Count == 0 ? null : vram.Max());
            })
            .OrderByDescending(s => s.AverageCpuPercent)
            .ToList();
    }
}
