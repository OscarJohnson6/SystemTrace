using System.Globalization;

namespace SystemTrace.Linux;

/// <summary>
/// Pure parsers for Linux system files. They take file contents rather than paths so
/// they can be tested on any OS with captured samples.
/// </summary>
internal static class ProcParsers
{
    /// <summary>Parses os-release(5): KEY=VALUE lines, values optionally quoted.</summary>
    public static Dictionary<string, string> ParseOsRelease(string contents)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var rawLine in contents.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            var separator = line.IndexOf('=');
            if (separator <= 0)
            {
                continue;
            }

            var key = line[..separator];
            var value = line[(separator + 1)..];
            if (value.Length >= 2 && (value[0] == '"' || value[0] == '\'') && value[^1] == value[0])
            {
                value = value[1..^1].Replace("\\\"", "\"", StringComparison.Ordinal);
            }

            result[key] = value;
        }

        return result;
    }

    /// <summary>
    /// Returns the x86 "model name" from /proc/cpuinfo. ARM kernels (including the
    /// Raspberry Pi) don't report a model name, so this returns null there.
    /// </summary>
    public static string? ParseCpuModel(string contents) =>
        FindColonValue(contents, "model name");

    /// <summary>Returns MemTotal from /proc/meminfo in bytes (the file reports kB, meaning KiB).</summary>
    public static ulong? ParseMemTotalBytes(string contents)
    {
        var value = FindColonValue(contents, "MemTotal");
        if (value is null || !value.EndsWith(" kB", StringComparison.Ordinal))
        {
            return null;
        }

        return ulong.TryParse(value[..^3].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var kib)
            ? kib * 1024
            : null;
    }

    /// <summary>Device-tree strings are NUL-terminated; strip that and surrounding whitespace.</summary>
    public static string? CleanDeviceTreeString(string? contents)
    {
        var cleaned = contents?.TrimEnd('\0').Trim();
        return string.IsNullOrEmpty(cleaned) ? null : cleaned;
    }

    /// <summary>Parses the DMI firmware date in /sys/class/dmi/id/bios_date, which is "MM/DD/YYYY".</summary>
    public static DateOnly? ParseDmiDate(string? contents) =>
        DateOnly.TryParseExact(contents?.Trim(), "MM/dd/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date
            : null;

    // Finds the first "key : value" line, as used by /proc/cpuinfo and /proc/meminfo.
    private static string? FindColonValue(string contents, string key)
    {
        foreach (var line in contents.Split('\n'))
        {
            var separator = line.IndexOf(':');
            if (separator > 0 && line[..separator].Trim() == key)
            {
                var value = line[(separator + 1)..].Trim();
                return value.Length == 0 ? null : value;
            }
        }

        return null;
    }
}
