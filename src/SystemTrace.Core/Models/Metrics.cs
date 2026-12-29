using System.Globalization;

namespace SystemTrace.Core.Models;

/// <summary>
/// Metric names used in recordings. The unit is part of the name, so a stored value can never
/// be misread: GPU utilization and VRAM in use are different measurements, with different units.
/// </summary>
public static class MetricNames
{
    public const string CpuTotal = "cpu.total.utilization_percent";

    /// <summary>The busiest logical processor. One saturated core can limit a program while the total looks low.</summary>
    public const string CpuBusiestCore = "cpu.core.max.utilization_percent";

    public const string MemoryUsed = "memory.used_percent";
    public const string MemoryAvailable = "memory.available_bytes";

    /// <summary>Programs the Linux kernel killed since the previous sample because memory ran out. Linux only.</summary>
    public const string OomKills = "memory.oom_kills";

    /// <summary>The busiest GPU engine type, which is what Task Manager shows as GPU utilization.</summary>
    public const string GpuUtilization = "gpu.utilization_percent";

    public const string Gpu3D = "gpu.engine.3d.utilization_percent";

    /// <summary>VRAM allocated, which is not how busy the memory is: a GPU can hold full VRAM while idle.</summary>
    public const string GpuDedicatedMemory = "gpu.vram.dedicated_bytes";

    public const string GpuSharedMemory = "gpu.vram.shared_bytes";

    /// <summary>Percentage of time the physical disk was busy. Busy is not the same as slow; see <see cref="DiskLatency"/>.</summary>
    public static string DiskActive(string disk) => string.Create(CultureInfo.InvariantCulture, $"disk.{disk}.active_percent");

    /// <summary>Average time per read or write, in milliseconds.</summary>
    public static string DiskLatency(string disk) => string.Create(CultureInfo.InvariantCulture, $"disk.{disk}.latency_ms");

    /// <summary>The whole processor chip, not its hottest core. Linux only so far.</summary>
    public const string CpuTemperature = "cpu.temperature_celsius";

    public const string GpuTemperature = "gpu.temperature_celsius";

    private const double GiB = 1024.0 * 1024 * 1024;

    /// <summary>How to show a metric: a readable label, a display unit, and a sort order that groups related metrics.</summary>
    public static MetricDisplay Describe(string metric)
    {
        switch (metric)
        {
            case CpuTotal: return new("CPU total", "%", 1, true, 0);
            case CpuBusiestCore: return new("Busiest CPU core", "%", 1, true, 1);
            case MemoryUsed: return new("Memory in use", "%", 1, true, 2);
            case MemoryAvailable: return new("Memory available", "GiB", GiB, false, 3);
            case OomKills: return new("Out-of-memory kills", string.Empty, 1, false, 8);
            case GpuUtilization: return new("GPU", "%", 1, true, 4);
            case Gpu3D: return new("GPU 3D engine", "%", 1, true, 5);
            case GpuDedicatedMemory: return new("VRAM in use", "GiB", GiB, false, 6);
            case GpuSharedMemory: return new("Shared GPU memory", "GiB", GiB, false, 7);
            case CpuTemperature: return new("CPU temperature", "°C", 1, false, 9);
            case GpuTemperature: return new("GPU temperature", "°C", 1, false, 9);
        }

        // disk.<n>.active_percent and disk.<n>.latency_ms, ordered by disk number.
        var parts = metric.Split('.');
        if (parts is ["disk", var disk, var kind] && int.TryParse(disk, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
        {
            return kind == "active_percent"
                ? new($"Disk {disk} active", "%", 1, true, 10 + (number * 2))
                : new($"Disk {disk} response time", "ms", 1, false, 11 + (number * 2));
        }

        // Linux names disks instead of numbering them: disk.sda.active_percent, disk.nvme0n1.latency_ms.
        if (parts is ["disk", var name, "active_percent" or "latency_ms"])
        {
            return parts[2] == "active_percent"
                ? new($"Disk {name} active", "%", 1, true, 500)
                : new($"Disk {name} response time", "ms", 1, false, 501);
        }

        return new(metric, string.Empty, 1, false, 1000);
    }
}

/// <param name="Divisor">Stored value ÷ divisor = displayed value (bytes → GiB).</param>
/// <param name="IsPercent">Bounded 0–100, so charts share a fixed scale and "time at 90% or more" applies.</param>
public sealed record MetricDisplay(string Label, string Unit, double Divisor, bool IsPercent, int Order);

/// <summary>Every metric read at one moment. A metric the platform could not read is absent, never zero.</summary>
public sealed record MetricSample(DateTimeOffset Timestamp, IReadOnlyDictionary<string, double> Values);

/// <param name="StoppedAt">Null if recording ended without stopping cleanly, e.g. a crash or power loss: exactly the recordings worth keeping.</param>
public sealed record RecordingSession(long Id, DateTimeOffset StartedAt, DateTimeOffset? StoppedAt, TimeSpan Interval, int SampleCount);
