using System.Diagnostics;
using System.Runtime.Versioning;
using SystemTrace.Core.Interfaces;
using SystemTrace.Core.Models;

namespace SystemTrace.Linux;

/// <summary>
/// Reads hardware load from /proc and /sys. Needs no root. In a memory-limited container, memory is measured against
/// the container's own limit; CPU and disks are always the whole machine's. Graphics cards are read where the driver says how
/// busy they are (AMD, Raspberry Pi).
/// </summary>
[SupportedOSPlatform("linux")]
public sealed class LinuxMetricSource : IMetricSource
{
    private const string Cgroup = "/sys/fs/cgroup";

    private Dictionary<string, CpuTimes> _cpu = [];
    private Dictionary<string, DiskCounters> _disks = [];
    private ulong? _oomKills;
    private long _sampledAt;
    private readonly LinuxSensors _sensors = new();

    public IReadOnlyDictionary<string, double> Sample()
    {
        var values = new Dictionary<string, double>(StringComparer.Ordinal);
        var now = Stopwatch.GetTimestamp();
        AddCpu(values);
        AddMemory(values);
        AddDisks(values, Stopwatch.GetElapsedTime(_sampledAt, now));
        _sensors.Read(values);
        _sampledAt = now;
        return values;
    }

    public void Dispose()
    {
        // Files are opened and closed within each reading; nothing to release.
    }

    private void AddCpu(Dictionary<string, double> values)
    {
        var current = SysFs.ReadOrNull("/proc/stat") is { } text ? MetricParsers.ParseCpuTimes(text) : [];
        double? busiest = null;
        foreach (var (name, times) in current)
        {
            if (!_cpu.TryGetValue(name, out var before) || MetricParsers.CpuPercent(before, times) is not { } percent)
            {
                continue;
            }

            if (name == "cpu")
            {
                values[MetricNames.CpuTotal] = percent;
            }
            else
            {
                busiest = Math.Max(busiest ?? 0, percent);
            }
        }

        if (busiest is { } core)
        {
            values[MetricNames.CpuBusiestCore] = core;
        }

        _cpu = current;
    }

    private void AddMemory(Dictionary<string, double> values)
    {
        var events = SysFs.ReadOrNull($"{Cgroup}/memory.events");
        var memory = MetricParsers.ParseCgroupMemory(
                SysFs.ReadOrNull($"{Cgroup}/memory.max"), SysFs.ReadOrNull($"{Cgroup}/memory.current"), SysFs.ReadOrNull($"{Cgroup}/memory.stat"))
            ?? (SysFs.ReadOrNull("/proc/meminfo") is { } text ? MetricParsers.ParseMemory(text) : null);
        if (memory is var (total, available))
        {
            values[MetricNames.MemoryUsed] = 100.0 * (total - available) / total;
            values[MetricNames.MemoryAvailable] = available;
        }

        // A container has its own count; otherwise the kernel's count for the whole machine.
        var kills = MetricParsers.FindCounter(events, "oom_kill")
            ?? MetricParsers.FindCounter(SysFs.ReadOrNull("/proc/vmstat"), "oom_kill");
        if (kills is { } after && _oomKills is { } before && after >= before)
        {
            values[MetricNames.OomKills] = after - before;
        }

        _oomKills = kills;
    }

    private void AddDisks(Dictionary<string, double> values, TimeSpan elapsed)
    {
        var current = SysFs.ReadOrNull("/proc/diskstats") is { } text ? MetricParsers.ParseDisks(text) : [];
        foreach (var (name, counters) in current)
        {
            if (!_disks.TryGetValue(name, out var before) || !IsPhysicalDisk(name))
            {
                continue;
            }

            if (MetricParsers.DiskActivePercent(before, counters, elapsed) is { } active)
            {
                values[MetricNames.DiskActive(name)] = active;
            }

            if (MetricParsers.DiskLatencyMs(before, counters) is { } latency)
            {
                values[MetricNames.DiskLatency(name)] = latency;
            }
        }

        _disks = current;
    }

    // /sys/block lists whole disks, not partitions; only real (or virtual machine) disks have a "device" entry,
    // which leaves out loop devices, RAM disks and device-mapper volumes that would count the same I/O twice.
    private static bool IsPhysicalDisk(string name) => Path.Exists($"/sys/block/{name}/device");
}
