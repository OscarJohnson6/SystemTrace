using System.Diagnostics;
using System.Globalization;
using System.Runtime.Versioning;
using SystemTrace.Core.Interfaces;
using SystemTrace.Core.Models;

namespace SystemTrace.Linux;

/// <summary>Reads per-program usage from /proc/[pid]. GPU use isn't read on Linux yet.</summary>
/// <remarks>
/// Linux lets only root (or the same user) read another process's I/O, so without root other users' programs have an
/// unknown (null) disk figure, not 0. CPU and memory are readable for all.
/// </remarks>
[SupportedOSPlatform("linux")]
public sealed class LinuxProcessSource : IProcessSource
{
    private readonly record struct ProcessKey(int Pid, ulong StartTicks);

    private readonly record struct Reading(string Name, ulong CpuTicks, ulong PrivateBytes, ulong? IoBytes);

    private Dictionary<ProcessKey, Reading>? _previous;
    private ulong _previousTotal;
    private long _sampledAt;

    public IReadOnlyList<ProcessUsage>? Sample()
    {
        var now = Stopwatch.GetTimestamp();
        var stat = SysFs.ReadOrNull("/proc/stat");
        var total = stat is null ? 0 : MetricParsers.ParseCpuTimes(stat).GetValueOrDefault("cpu").Total;
        var current = ReadAll();

        var before = _previous;
        var totalTicks = total > _previousTotal ? total - _previousTotal : 0;
        var seconds = Stopwatch.GetElapsedTime(_sampledAt, now).TotalSeconds;
        _previous = current;
        _previousTotal = total;
        _sampledAt = now;
        if (before is null || totalTicks == 0 || seconds <= 0)
        {
            return null;
        }

        // Dividing by the ticks of all CPUs together makes 100% the whole CPU, as on Windows.
        // A process that wasn't there before started since, so everything it used belongs to this interval.
        return current
            .GroupBy(p => p.Value.Name, StringComparer.Ordinal)
            .Select(g => new ProcessUsage(
                g.Key,
                g.Count(),
                Math.Min(100, 100.0 * g.Sum(p => Increase(before.GetValueOrDefault(p.Key).CpuTicks, p.Value.CpuTicks)) / totalTicks),
                (long)g.Sum(p => (double)p.Value.PrivateBytes),
                // One unreadable process makes the program's total unknown; a partial sum would look like a real one.
                g.Any(p => p.Value.IoBytes is null)
                    ? null
                    : g.Sum(p => Increase(before.GetValueOrDefault(p.Key).IoBytes ?? 0, p.Value.IoBytes ?? 0)) / seconds))
            .ToList();
    }

    public void Dispose()
    {
        // Files are opened and closed within each reading; nothing to release.
    }

    private static double Increase(ulong before, ulong after) => after > before ? after - before : 0;

    private static Dictionary<ProcessKey, Reading> ReadAll()
    {
        var result = new Dictionary<ProcessKey, Reading>();
        foreach (var folder in Directory.EnumerateDirectories("/proc"))
        {
            // A process can end between listing and reading it; then its files are gone and it's skipped.
            if (int.TryParse(Path.GetFileName(folder), NumberStyles.None, CultureInfo.InvariantCulture, out var pid)
                && SysFs.ReadOrNull($"{folder}/stat") is { } stat
                && MetricParsers.ParseProcess(stat) is { } process)
            {
                var status = SysFs.ReadOrNull($"{folder}/status") ?? string.Empty;
                var io = SysFs.ReadOrNull($"{folder}/io");
                result[new ProcessKey(pid, process.StartTicks)] = new Reading(
                    process.Name,
                    process.CpuTicks,
                    MetricParsers.ParseKibibytes(status, "RssAnon") ?? 0, // Kernel threads have no memory of their own.
                    io is null ? null : MetricParsers.ParseColonNumber(io, "rchar") + MetricParsers.ParseColonNumber(io, "wchar"));
            }
        }

        return result;
    }
}
