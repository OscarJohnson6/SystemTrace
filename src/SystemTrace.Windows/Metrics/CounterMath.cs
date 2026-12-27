using System.Globalization;

namespace SystemTrace.Windows.Metrics;

/// <summary>Pure conversions from Windows performance counter readings to metrics. Tested without real counters.</summary>
internal static class CounterMath
{
    private const string EngineTypeMarker = "_engtype_";

    /// <summary>"pid_1234_luid_0x0_0xD2E6_phys_0_eng_0_engtype_3D" → "3D".</summary>
    public static string? EngineType(string instanceName)
    {
        var index = instanceName.LastIndexOf(EngineTypeMarker, StringComparison.OrdinalIgnoreCase);
        return index < 0 ? null : instanceName[(index + EngineTypeMarker.Length)..];
    }

    /// <summary>
    /// "GPU Engine" has one instance per process per engine. Task Manager adds them up per engine type
    /// (3D, Copy, VideoDecode, ...) and shows the busiest type as the GPU's utilization.
    /// </summary>
    /// <returns>Overall utilization (busiest type) and the 3D engine's utilization, each capped at 100.</returns>
    public static (double Overall, double ThreeD) GpuUtilization(IReadOnlyDictionary<string, double> utilizationByInstance)
    {
        var byType = utilizationByInstance
            .Select(kv => (Type: EngineType(kv.Key), kv.Value))
            .Where(x => x.Type is not null)
            .GroupBy(x => x.Type!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => Math.Min(100, g.Sum(x => x.Value)), StringComparer.OrdinalIgnoreCase);

        return (byType.Count == 0 ? 0 : byType.Values.Max(), byType.GetValueOrDefault("3D"));
    }

    /// <summary>PhysicalDisk instances are named "0 C:" or "1 D: E:"; the leading number identifies the physical disk.</summary>
    public static string? DiskNumber(string instanceName)
    {
        var number = instanceName.Split(' ', 2)[0];
        return int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out _) ? number : null;
    }

    /// <summary>
    /// CPU use from each core's "% User Time" and "% Privileged Time", which count time spent working. The more obvious
    /// "% Processor Time" is 100% minus idle time, and Windows can credit a sleeping core's idle time to a later reading.
    /// That core then goes negative, and "_Total" includes the negatives: it can say 0% while another core is half busy.
    /// </summary>
    /// <returns>The average over all cores and the busiest one, each 0-100; null if a core lacks either counter.</returns>
    public static (double Total, double BusiestCore)? CpuUtilization(
        IReadOnlyDictionary<string, double> userTime, IReadOnlyDictionary<string, double> privilegedTime)
    {
        var cores = new List<double>();
        foreach (var (core, user) in userTime.Where(kv => kv.Key != "_Total"))
        {
            if (!privilegedTime.TryGetValue(core, out var privileged))
            {
                return null;
            }

            cores.Add(Math.Clamp(user + privileged, 0, 100));
        }

        return cores.Count == 0 ? null : (cores.Average(), cores.Max());
    }

    /// <summary>"% Idle Time" can exceed 100 or dip below 0 from rounding between readings; active time is clamped to 0–100.</summary>
    public static double ActivePercent(double idlePercent) => Math.Clamp(100 - idlePercent, 0, 100);

    /// <summary>
    /// Average time per read or write. Windows reports 0 when the disk completed none, but then there is nothing to
    /// average, so it's null rather than an instant response.
    /// </summary>
    public static double? LatencyMs(double secondsPerTransfer, double transfersPerSecond) =>
        transfersPerSecond > 0 ? secondsPerTransfer * 1000 : null;

    /// <summary>"Process" instances are named "chrome", "chrome#1", "chrome#2"...; the program is the part before '#'.</summary>
    public static string ProcessName(string instanceName)
    {
        var hash = instanceName.IndexOf('#', StringComparison.Ordinal);
        return hash < 0 ? instanceName : instanceName[..hash];
    }

    /// <summary>
    /// Which instance name each process had in the previous reading. The start time matters because Windows reuses
    /// process IDs. Processes that weren't there before are left out: they have nothing to compare with.
    /// </summary>
    /// <returns>Instance name now → instance name before.</returns>
    public static Dictionary<string, string> PairProcesses(
        IReadOnlyDictionary<string, (long Id, long Started)> before, IReadOnlyDictionary<string, (long Id, long Started)> now)
    {
        var nameBefore = new Dictionary<(long Id, long Started), string>();
        foreach (var (name, process) in before)
        {
            nameBefore.TryAdd(process, name); // "Idle" and "_Total" share ID 0; neither is a program.
        }

        return now
            .Where(kv => nameBefore.ContainsKey(kv.Value))
            .ToDictionary(kv => kv.Key, kv => nameBefore[kv.Value], StringComparer.Ordinal);
    }

    /// <summary>"pid_1234_luid_0x0_0xD2E6_phys_0_eng_0_engtype_3D" → 1234; null for instances without a process ID.</summary>
    public static int? ProcessId(string instanceName)
    {
        if (!instanceName.StartsWith("pid_", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var end = instanceName.IndexOf('_', 4);
        var digits = end < 0 ? instanceName[4..] : instanceName[4..end];
        return int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var pid) ? pid : null;
    }

    /// <summary>
    /// A process's GPU utilization as Task Manager shows it: its engines added up per engine type, then the busiest type.
    /// </summary>
    /// <returns>Process ID → utilization (0–100).</returns>
    public static Dictionary<int, double> GpuByProcess(IReadOnlyDictionary<string, double> utilizationByInstance) =>
        utilizationByInstance
            .Select(kv => (Pid: ProcessId(kv.Key), Type: EngineType(kv.Key), kv.Value))
            .Where(x => x.Pid is not null && x.Type is not null)
            .GroupBy(x => (x.Pid!.Value, Type: x.Type!.ToUpperInvariant()))
            .Select(g => (Pid: g.Key.Value, Utilization: g.Sum(x => x.Value)))
            .GroupBy(x => x.Pid)
            .ToDictionary(g => g.Key, g => Math.Min(100, g.Max(x => x.Utilization)));
}
