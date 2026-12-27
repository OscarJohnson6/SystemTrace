using System.Globalization;
using SystemTrace.Core.Models;

namespace SystemTrace.Core.Analysis;

/// <param name="Label">E.g. "Disk 1 (C:) active Example SSD 4TB" rather than "Disk 1 active".</param>
/// <param name="Stats">E.g. "range 1.1–7.7 GiB of 8.0 GiB, average 6.8 GiB, peak at 20:44:14".</param>
/// <param name="Total">The metric's maximum possible value in display units, when known (total VRAM, total RAM).</param>
public sealed record MetricDescription(string Label, string Stats, double? Total);

/// <summary>
/// Puts a recorded metric in the context of the hardware it was recorded on: names disks by drive letter and
/// model, gives the CPU's processor count, and states ranges against totals. Pure, so it is tested with
/// made-up snapshots.
/// </summary>
public static class MetricContext
{
    private const double GiB = 1024.0 * 1024 * 1024;

    /// <summary>
    /// False for a metric of hardware this PC doesn't have. Windows reports 0 dedicated video memory in use for a GPU
    /// that has none and shares the PC's memory; showing that suggests an unused card rather than no card. A GPU with its
    /// own memory that was idle the whole time still counts, since its size is known.
    /// </summary>
    public static bool Applies(MetricSummary m, ConfigurationSnapshot? hardware) =>
        m.Metric != MetricNames.GpuDedicatedMemory
        || m.Max > 0
        || hardware is not { Gpus.Count: > 0 }
        || hardware.Gpus.Any(g => g.DedicatedMemoryBytes > 0);

    /// <param name="hardware">The configuration snapshot nearest the recording; null gives plain labels.</param>
    public static MetricDescription Describe(MetricSummary m, ConfigurationSnapshot? hardware)
    {
        var label = m.Display.Label;
        double? total = null;
        string? ofTotal = null;

        var logical = hardware?.System.Cpu.LogicalProcessorCount;
        var ramGiB = hardware?.System.Memory.TotalPhysicalBytes / GiB;
        var gpu = hardware?.Gpus.FirstOrDefault(g => g.DedicatedMemoryBytes is not null)
            ?? (hardware is { Gpus.Count: > 0 } ? hardware.Gpus[0] : null);

        switch (m.Metric)
        {
            case MetricNames.CpuTotal when logical is { } n:
                label = $"CPU total ({n} logical processors)";
                break;
            case MetricNames.CpuBusiestCore when logical is { } n:
                label = $"Busiest CPU core (of {n})";
                break;
            case MetricNames.MemoryUsed when ramGiB is { } ram:
                // In GiB rather than repeating the percentages: short enough that the peak time isn't cut off.
                return new MetricDescription(
                    label,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"range ({m.Min / 100 * ram:0.0}–{m.Max / 100 * ram:0.0} GiB in use) of {ram:0.0} GiB, average {Value(m.Average, m.Display)}, peak at {m.MaxAt.LocalDateTime:HH:mm:ss}"),
                    null);
            case MetricNames.MemoryAvailable when ramGiB is { } ram:
                ofTotal = string.Create(CultureInfo.InvariantCulture, $" of {ram:0.0} GiB");
                total = ram;
                break;
            case MetricNames.GpuUtilization or MetricNames.Gpu3D when gpu?.Name is { } name:
                label = $"{m.Display.Label} ({name})";
                break;
            case MetricNames.GpuDedicatedMemory when gpu?.DedicatedMemoryBytes is { } vram:
                total = vram / GiB;
                ofTotal = string.Create(CultureInfo.InvariantCulture, $" of {total:0.0} GiB");
                break;
            default:
                if (m.Metric.Split('.') is ["disk", var number, _]
                    && hardware?.Disks.FirstOrDefault(d => d.Number.ToString(CultureInfo.InvariantCulture) == number) is { } disk)
                {
                    var letters = disk.DriveLetters.Count == 0 ? string.Empty : $" ({string.Join(", ", disk.DriveLetters)})";
                    label = $"{m.Display.Label.Replace($"Disk {number}", $"Disk {number}{letters}", StringComparison.Ordinal)} {disk.Model}".TrimEnd();
                }

                break;
        }

        var stats = $"range {Value(m.Min, m.Display)}–{Value(m.Max, m.Display)}{ofTotal}, average {Value(m.Average, m.Display)}, "
            + string.Create(CultureInfo.InvariantCulture, $"peak at {m.MaxAt.LocalDateTime:HH:mm:ss}");
        return new MetricDescription(label, stats, total);
    }

    public static string Value(double value, MetricDisplay display) =>
        display.Unit == "%"
            ? string.Create(CultureInfo.InvariantCulture, $"{value:0.0}%")
            : string.Create(CultureInfo.InvariantCulture, $"{value:0.0} {display.Unit}");
}
