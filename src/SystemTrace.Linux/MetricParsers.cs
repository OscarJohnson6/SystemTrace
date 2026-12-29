using System.Globalization;

namespace SystemTrace.Linux;

/// <summary>Time one CPU (or all of them together) has spent since boot, in clock ticks.</summary>
internal readonly record struct CpuTimes(ulong Busy, ulong Total);

/// <summary>One disk's counters since boot, from /proc/diskstats.</summary>
/// <param name="Transfers">Completed reads and writes.</param>
/// <param name="TransferMs">Time all those transfers took, added up.</param>
/// <param name="ActiveMs">Time at least one transfer was in progress.</param>
internal readonly record struct DiskCounters(ulong Transfers, ulong TransferMs, ulong ActiveMs);

/// <summary>One process from /proc/[pid]/stat.</summary>
/// <param name="StartTicks">When it started. With the PID this identifies a process: Linux reuses PIDs.</param>
internal readonly record struct ProcessTimes(string Name, ulong CpuTicks, ulong StartTicks);

/// <summary>
/// Pure parsers and rate calculations for live readings. Anything missing, malformed or impossible gives null:
/// a reading that can't be trusted is left out of the recording, never replaced with a guess or a zero.
/// </summary>
internal static class MetricParsers
{
    /// <summary>Parses the "cpu" (key "cpu") and "cpu0", "cpu1"... lines of /proc/stat.</summary>
    public static Dictionary<string, CpuTimes> ParseCpuTimes(string contents)
    {
        var result = new Dictionary<string, CpuTimes>(StringComparer.Ordinal);
        foreach (var line in contents.Split('\n'))
        {
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 9 || !parts[0].StartsWith("cpu", StringComparison.Ordinal))
            {
                continue;
            }

            // user nice system idle iowait irq softirq steal. The guest columns after these are already part of user.
            var ticks = new ulong[8];
            var valid = true;
            for (var i = 0; i < ticks.Length && valid; i++)
            {
                valid = TryNumber(parts[i + 1], out ticks[i]);
            }

            if (valid)
            {
                var total = ticks.Aggregate(0UL, (sum, t) => unchecked(sum + t));
                var idle = unchecked(ticks[3] + ticks[4]);
                if (idle <= total)
                {
                    result[parts[0]] = new CpuTimes(total - idle, total);
                }
            }
        }

        return result;
    }

    /// <summary>Busy share between two readings; null if no time passed or a counter went backwards.</summary>
    public static double? CpuPercent(CpuTimes before, CpuTimes after) =>
        after.Total > before.Total && after.Busy >= before.Busy
            ? Math.Min(100, 100.0 * (after.Busy - before.Busy) / (after.Total - before.Total))
            : null;

    /// <summary>
    /// Total and available memory from /proc/meminfo; null unless both are present and possible together.
    /// </summary>
    public static (ulong Total, ulong Available)? ParseMemory(string contents) =>
        ParseKibibytes(contents, "MemTotal") is { } total and > 0
        && ParseKibibytes(contents, "MemAvailable") is { } available
        && available <= total
            ? (total, available)
            : null;

    /// <summary>
    /// The same two numbers for a memory-limited container, from its cgroup v2 files. Null when there is no limit.
    /// </summary>
    /// <remarks>
    /// /proc/meminfo shows the whole machine even inside a container, so a container about to be killed at its own
    /// limit would look fine. inactive_file is cached file data the kernel drops when memory is needed, so, as in
    /// MemAvailable, it counts as available.
    /// </remarks>
    public static (ulong Total, ulong Available)? ParseCgroupMemory(string? max, string? current, string? stat)
    {
        if (!TryNumber(max?.Trim(), out var limit) || limit == 0 || !TryNumber(current?.Trim(), out var used))
        {
            return null;
        }

        var reclaimable = FindCounter(stat, "inactive_file") ?? 0;
        used = used > reclaimable ? used - reclaimable : 0;
        return (limit, limit > used ? limit - used : 0);
    }

    /// <summary>Finds "name value" in files like /proc/vmstat, memory.stat and memory.events.</summary>
    public static ulong? FindCounter(string? contents, string name)
    {
        foreach (var line in (contents ?? string.Empty).Split('\n'))
        {
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2 && parts[0] == name)
            {
                return TryNumber(parts[1], out var value) ? value : null;
            }
        }

        return null;
    }

    /// <summary>Parses /proc/diskstats, keyed by device name ("sda", "nvme0n1", and partitions such as "sda1").</summary>
    public static Dictionary<string, DiskCounters> ParseDisks(string contents)
    {
        var result = new Dictionary<string, DiskCounters>(StringComparer.Ordinal);
        foreach (var line in contents.Split('\n'))
        {
            // major minor name reads merged sectors readMs writes merged sectors writeMs inProgress activeMs ...
            var p = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (p.Length >= 13
                && TryNumber(p[3], out var reads) && TryNumber(p[6], out var readMs)
                && TryNumber(p[7], out var writes) && TryNumber(p[10], out var writeMs)
                && TryNumber(p[12], out var activeMs))
            {
                result[p[2]] = new DiskCounters(unchecked(reads + writes), unchecked(readMs + writeMs), activeMs);
            }
        }

        return result;
    }

    public static double? DiskActivePercent(DiskCounters before, DiskCounters after, TimeSpan elapsed) =>
        elapsed > TimeSpan.Zero && after.ActiveMs >= before.ActiveMs
            ? Math.Min(100, 100.0 * (after.ActiveMs - before.ActiveMs) / elapsed.TotalMilliseconds)
            : null;

    /// <summary>Average time per transfer; null when nothing was transferred, since there is nothing to average.</summary>
    public static double? DiskLatencyMs(DiskCounters before, DiskCounters after) =>
        after.Transfers > before.Transfers && after.TransferMs >= before.TransferMs
            ? (double)(after.TransferMs - before.TransferMs) / (after.Transfers - before.Transfers)
            : null;

    /// <summary>Parses /proc/[pid]/stat. The name is in parentheses and may itself contain spaces and parentheses.</summary>
    public static ProcessTimes? ParseProcess(string contents)
    {
        var open = contents.IndexOf('(', StringComparison.Ordinal);
        var close = contents.LastIndexOf(')');
        if (open < 0 || close <= open)
        {
            return null;
        }

        // Fields after the name start at field 3 (state); utime is 14, stime 15, starttime 22.
        var fields = contents[(close + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return fields.Length > 19
            && TryNumber(fields[11], out var user) && TryNumber(fields[12], out var system) && TryNumber(fields[19], out var start)
                ? new ProcessTimes(contents[(open + 1)..close], unchecked(user + system), start)
                : null;
    }

    /// <summary>Reads a "Key:   123 kB" line in bytes, as in /proc/meminfo and /proc/[pid]/status.</summary>
    public static ulong? ParseKibibytes(string contents, string key)
    {
        foreach (var line in contents.Split('\n'))
        {
            if (line.StartsWith(key, StringComparison.Ordinal) && line.Length > key.Length && line[key.Length] == ':')
            {
                var parts = line[(key.Length + 1)..].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                return parts is [var number, "kB"] && TryNumber(number, out var kib) && kib <= ulong.MaxValue / 1024 ? kib * 1024 : null;
            }
        }

        return null;
    }

    /// <summary>Reads a "key: 123" line, as in /proc/[pid]/io.</summary>
    public static ulong? ParseColonNumber(string contents, string key)
    {
        foreach (var line in contents.Split('\n'))
        {
            if (line.StartsWith(key + ":", StringComparison.Ordinal))
            {
                return TryNumber(line[(key.Length + 1)..].Trim(), out var value) ? value : null;
            }
        }

        return null;
    }

    private static bool TryNumber(string? text, out ulong value) =>
        ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value);

    // "render  602978876240645  12  3456": a name, the time, how many jobs, and the time worked, both in nanoseconds.
    public static IReadOnlyDictionary<string, GpuQueue> ParseGpuQueues(string text)
    {
        var queues = new Dictionary<string, GpuQueue>(StringComparer.Ordinal);
        foreach (var line in text.Split('\n'))
        {
            if (line.Split('\t', StringSplitOptions.TrimEntries) is [var name, var time, _, var worked]
                && ulong.TryParse(time, NumberStyles.None, CultureInfo.InvariantCulture, out var t)
                && ulong.TryParse(worked, NumberStyles.None, CultureInfo.InvariantCulture, out var w)
                && name != "cpu") // Work the driver does on the processor.
            {
                queues[name] = new GpuQueue(t, w);
            }
        }

        return queues;
    }

    /// <summary>The busiest queue, as Windows shows the busiest engine. Null when no time passed or a counter restarted.</summary>
    public static double? GpuPercent(IReadOnlyDictionary<string, GpuQueue> before, IReadOnlyDictionary<string, GpuQueue> after) =>
        after.Max(q => before.TryGetValue(q.Key, out var b) && q.Value.Time > b.Time && q.Value.Worked >= b.Worked
            ? Math.Min(100, 100.0 * (q.Value.Worked - b.Worked) / (q.Value.Time - b.Time))
            : (double?)null);
}

/// <summary>One kind of work a graphics card does: when it was read, and how long it has worked in total.</summary>
internal readonly record struct GpuQueue(ulong Time, ulong Worked);
