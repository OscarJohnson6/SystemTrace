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
}

/// <summary>Every metric read at one moment. A metric the platform could not read is absent, never zero.</summary>
public sealed record MetricSample(DateTimeOffset Timestamp, IReadOnlyDictionary<string, double> Values);

/// <param name="StoppedAt">Null if recording ended without stopping cleanly, e.g. a crash or power loss: exactly the recordings worth keeping.</param>
public sealed record RecordingSession(long Id, DateTimeOffset StartedAt, DateTimeOffset? StoppedAt, TimeSpan Interval, int SampleCount);
