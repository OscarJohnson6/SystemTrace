using System.Globalization;
using SystemTrace.Core.Models;

namespace SystemTrace.Linux;

/// <summary>
/// Temperatures and graphics card load from the kernel's own files, which need no rights. Which sensors exist differs per
/// PC: what isn't there, or isn't clearly the CPU's or the graphics card's, is left out.
/// </summary>
/// <param name="sys">Replaced in tests by a folder with made-up sensors.</param>
internal sealed class LinuxSensors(string sys = "/sys")
{
    private static readonly string[] CpuSensors = ["coretemp", "k10temp", "zenpower", "cpu_thermal"];
    private static readonly string[] GpuSensors = ["amdgpu", "radeon", "nouveau"];

    private readonly IReadOnlyList<string> _cpu = FindCpu(sys);
    private readonly IReadOnlyList<string> _gpu = Sensors(sys, GpuSensors).Select(s => Path.Combine(s, "temp1_input")).ToList();
    private readonly IReadOnlyList<string> _cards = LinuxHardware.GraphicsCards(sys).Select(c => Path.Combine(c, "device")).ToList();
    private readonly Dictionary<string, IReadOnlyDictionary<string, GpuQueue>> _queues = [];

    public void Read(Dictionary<string, double> values)
    {
        Add(values, MetricNames.CpuTemperature, _cpu.Select(Temperature));
        Add(values, MetricNames.GpuTemperature, _gpu.Select(Temperature));
        Add(values, MetricNames.GpuUtilization, _cards.Select(Busy));
        Add(values, MetricNames.GpuDedicatedMemory, _cards.Select(c => Number(Path.Combine(c, "mem_info_vram_used"))));
    }

    // With several, the highest: the hottest or busiest is the one that matters.
    private static void Add(Dictionary<string, double> values, string metric, IEnumerable<double?> readings)
    {
        if (readings.Max() is { } value)
        {
            values[metric] = value;
        }
    }

    private double? Busy(string card)
    {
        // AMD gives the percentage itself; the Raspberry Pi gives how long each queue has worked in total.
        if (Number(Path.Combine(card, "gpu_busy_percent")) is >= 0 and <= 100 and var percent)
        {
            return percent;
        }

        if (SysFs.ReadOrNull(Path.Combine(card, "gpu_stats")) is not { } text)
        {
            return null;
        }

        var now = MetricParsers.ParseGpuQueues(text);
        var before = _queues.GetValueOrDefault(card);
        _queues[card] = now;
        return before is null ? null : MetricParsers.GpuPercent(before, now);
    }

    private static double? Number(string path) =>
        double.TryParse(SysFs.ReadOrNull(path), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;

    // In thousandths of a degree. A sensor that isn't connected can report nonsense such as -273 or 255.
    private static double? Temperature(string path) => Number(path) / 1000 is > -40 and < 150 and var celsius ? celsius : null;

    private static IEnumerable<string> Sensors(string sys, string[] names) =>
        SysFs.Folders(Path.Combine(sys, "class/hwmon")).Where(s => names.Contains(SysFs.ReadOrNull(Path.Combine(s, "name"))?.Trim()));

    private static List<string> FindCpu(string sys)
    {
        var inputs = new List<string>();
        foreach (var sensor in Sensors(sys, CpuSensors))
        {
            // Intel labels the whole chip "Package id 0" next to each core. AMD's "Tctl" can be raised on purpose to
            // control the fan, so "Tdie", the real one, wins where it exists.
            var labels = SysFs.Files(sensor, "temp*_label").ToLookup(f => SysFs.ReadOrNull(f)?.Trim() ?? string.Empty, f => f.Replace("_label", "_input", StringComparison.Ordinal));
            var chosen = labels.Where(l => l.Key.StartsWith("Package id", StringComparison.Ordinal)).SelectMany(l => l).Concat(labels["Tdie"]).ToList();
            inputs.AddRange(chosen.Count > 0 ? chosen : [Path.Combine(sensor, "temp1_input")]);
        }

        return inputs.Count > 0
            ? inputs
            : SysFs.Folders(Path.Combine(sys, "class/thermal"))
                .Where(z => SysFs.ReadOrNull(Path.Combine(z, "type"))?.Trim() is "x86_pkg_temp" or "cpu-thermal" or "cpu_thermal")
                .Select(z => Path.Combine(z, "temp"))
                .ToList();
    }
}
