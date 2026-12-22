namespace SystemTrace.Core.Models;

/// <summary>
/// How much one program used at one moment, all its processes together (every "chrome" counts as one Chrome).
/// </summary>
/// <param name="Name">The executable's name without ".exe", as Windows' counters name it.</param>
/// <param name="Instances">How many processes of that program were running.</param>
/// <param name="CpuPercent">Share of the whole CPU, as Task Manager shows it (100 = every logical processor busy).</param>
/// <param name="PrivateBytes">Memory only this program uses (private working set), as Task Manager's "Memory" column.</param>
/// <param name="DiskBytesPerSecond">All file, network and device I/O per second; null if the system doesn't let this user read it.</param>
public sealed record ProcessUsage(string Name, int Instances, double CpuPercent, long PrivateBytes, double? DiskBytesPerSecond)
{
    /// <summary>The busiest GPU engine type this program used, as Task Manager's "GPU" column; null if the GPU can't be read.</summary>
    public double? GpuPercent { get; init; }

    /// <summary>Dedicated video memory this program holds.</summary>
    public long? GpuDedicatedBytes { get; init; }
}

/// <summary>The busiest programs at one moment of a recording.</summary>
public sealed record ProcessSample(DateTimeOffset Timestamp, IReadOnlyList<ProcessUsage> Processes);
