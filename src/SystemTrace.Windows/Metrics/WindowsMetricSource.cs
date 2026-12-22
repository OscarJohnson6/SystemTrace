using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using SystemTrace.Core.Interfaces;
using SystemTrace.Core.Models;
using SystemTrace.Windows.Interop;

namespace SystemTrace.Windows.Metrics;

/// <summary>
/// Reads hardware load from Windows performance counters (the same source as Task Manager and
/// Resource Monitor). Needs no administrator rights.
/// </summary>
/// <remarks>Counter category names are localized; these English names work on English Windows installations.</remarks>
[SupportedOSPlatform("windows")]
public sealed class WindowsMetricSource : IMetricSource
{
    private readonly CategorySampler _processor = new("Processor");
    private readonly CategorySampler _disk = new("PhysicalDisk");
    private readonly CategorySampler _gpuEngine = new("GPU Engine");
    private readonly CategorySampler _gpuMemory = new("GPU Adapter Memory");

    public IReadOnlyDictionary<string, double> Sample()
    {
        var values = new Dictionary<string, double>(StringComparer.Ordinal);
        AddCpu(values);
        AddMemory(values);
        AddDisks(values);
        AddGpu(values);
        return values;
    }

    public void Dispose()
    {
        // Category readings hold no handles between calls; nothing to release.
    }

    private void AddCpu(Dictionary<string, double> values)
    {
        if (_processor.Sample()?.GetValueOrDefault("% Processor Time") is not { } perCpu)
        {
            return;
        }

        if (perCpu.TryGetValue("_Total", out var total))
        {
            values[MetricNames.CpuTotal] = total;
        }

        var cores = perCpu.Where(kv => kv.Key != "_Total").Select(kv => kv.Value).ToList();
        if (cores.Count > 0)
        {
            values[MetricNames.CpuBusiestCore] = cores.Max();
        }
    }

    // GlobalMemoryStatusEx's MemoryLoad is the same "memory in use" percentage Task Manager shows.
    private static void AddMemory(Dictionary<string, double> values)
    {
        var status = new Kernel32.MemoryStatusEx { Length = (uint)Marshal.SizeOf<Kernel32.MemoryStatusEx>() };
        if (Kernel32.GlobalMemoryStatusEx(ref status))
        {
            values[MetricNames.MemoryUsed] = status.MemoryLoad;
            values[MetricNames.MemoryAvailable] = status.AvailPhys;
        }
    }

    private void AddDisks(Dictionary<string, double> values)
    {
        if (_disk.Sample() is not { } disk)
        {
            return;
        }

        foreach (var (instance, idle) in disk.GetValueOrDefault("% Idle Time") ?? [])
        {
            if (CounterMath.DiskNumber(instance) is { } number)
            {
                values[MetricNames.DiskActive(number)] = CounterMath.ActivePercent(idle);
            }
        }

        var transfers = disk.GetValueOrDefault("Disk Transfers/sec") ?? [];
        foreach (var (instance, seconds) in disk.GetValueOrDefault("Avg. Disk sec/Transfer") ?? [])
        {
            if (CounterMath.DiskNumber(instance) is { } number
                && CounterMath.LatencyMs(seconds, transfers.GetValueOrDefault(instance)) is { } latency)
            {
                values[MetricNames.DiskLatency(number)] = latency;
            }
        }
    }

    private void AddGpu(Dictionary<string, double> values)
    {
        if (_gpuEngine.Sample()?.GetValueOrDefault("Utilization Percentage") is { } engines)
        {
            var (overall, threeD) = CounterMath.GpuUtilization(engines);
            values[MetricNames.GpuUtilization] = overall;
            values[MetricNames.Gpu3D] = threeD;
        }

        if (_gpuMemory.Sample() is { } memory)
        {
            if (memory.GetValueOrDefault("Dedicated Usage") is { Count: > 0 } dedicated)
            {
                values[MetricNames.GpuDedicatedMemory] = dedicated.Values.Sum();
            }

            if (memory.GetValueOrDefault("Shared Usage") is { Count: > 0 } shared)
            {
                values[MetricNames.GpuSharedMemory] = shared.Values.Sum();
            }
        }
    }
}
