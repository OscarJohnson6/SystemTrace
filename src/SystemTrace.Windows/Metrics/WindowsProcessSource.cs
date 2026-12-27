using System.Runtime.Versioning;
using SystemTrace.Core.Interfaces;
using SystemTrace.Core.Models;

namespace SystemTrace.Windows.Metrics;

/// <summary>
/// Reads per-program usage from Windows performance counters: the "Process" category for CPU, private memory and
/// I/O, and "GPU Engine" / "GPU Process Memory" for the GPU, which name processes by ID. Needs no administrator rights.
/// </summary>
/// <remarks>
/// Reading the whole Process category takes tens of milliseconds with hundreds of processes running, which is why
/// the recorder calls this every few seconds rather than every second.
/// </remarks>
[SupportedOSPlatform("windows")]
public sealed class WindowsProcessSource : IProcessSource
{
    private static readonly HashSet<string> NotPrograms = new(StringComparer.OrdinalIgnoreCase) { "_Total", "Idle" };

    private readonly CategorySampler _process = new("Process", instancesAreProcesses: true);
    private readonly CategorySampler _gpuEngine = new("GPU Engine");
    private readonly CategorySampler _gpuMemory = new("GPU Process Memory");

    public IReadOnlyList<ProcessUsage>? Sample()
    {
        var process = _process.Sample();
        var gpuEngines = _gpuEngine.Sample()?.GetValueOrDefault("Utilization Percentage");
        var gpuMemory = _gpuMemory.Sample()?.GetValueOrDefault("Dedicated Usage");
        if (process is null)
        {
            return null;
        }

        var cpu = process.GetValueOrDefault("% Processor Time") ?? [];
        var memory = process.GetValueOrDefault("Working Set - Private") ?? [];
        var io = process.GetValueOrDefault("IO Data Bytes/sec") ?? [];
        var ids = process.GetValueOrDefault("ID Process") ?? [];

        // GPU counters name processes by ID; the Process category maps each instance to its ID.
        var gpuByPid = gpuEngines is null ? null : CounterMath.GpuByProcess(gpuEngines);
        var vramByPid = gpuMemory?
            .Select(kv => (Pid: CounterMath.ProcessId(kv.Key), kv.Value))
            .Where(x => x.Pid is not null)
            .GroupBy(x => x.Pid!.Value)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Value));

        // "% Processor Time" is per logical processor (a process using 4 full cores shows 400%); Task Manager divides
        // by the processor count so 100% means the whole CPU, and so does this.
        var processors = Environment.ProcessorCount;

        return cpu.Keys
            .Where(instance => !NotPrograms.Contains(instance))
            .GroupBy(CounterMath.ProcessName, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var pids = g.Select(i => ids.TryGetValue(i, out var id) ? (int)id : -1).Where(id => id > 0).ToList();
                return new ProcessUsage(
                    g.Key,
                    g.Count(),
                    Math.Min(100, g.Sum(i => cpu[i]) / processors),
                    (long)g.Sum(i => memory.GetValueOrDefault(i)),
                    g.Sum(i => io.GetValueOrDefault(i)))
                {
                    GpuPercent = gpuByPid is null ? null : Math.Min(100, pids.Sum(pid => gpuByPid.GetValueOrDefault(pid))),
                    GpuDedicatedBytes = vramByPid is null ? null : (long)pids.Sum(pid => vramByPid.GetValueOrDefault(pid)),
                };
            })
            .ToList();
    }

    public void Dispose()
    {
        // Category readings hold no handles between calls; nothing to release.
    }
}
