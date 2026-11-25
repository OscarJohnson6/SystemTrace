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

    /// <summary>"% Idle Time" can exceed 100 or dip below 0 from rounding between readings; active time is clamped to 0–100.</summary>
    public static double ActivePercent(double idlePercent) => Math.Clamp(100 - idlePercent, 0, 100);
}
