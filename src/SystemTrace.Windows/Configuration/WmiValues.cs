using System.Globalization;

namespace SystemTrace.Windows.Configuration;

/// <summary>Pure conversions for values WMI reports in Windows-specific formats.</summary>
internal static class WmiValues
{
    // SMBIOS memory type codes (SMBIOS spec, type 17 "Memory Device", field "Memory Type").
    private static readonly Dictionary<uint, string> MemoryTypes = new()
    {
        [20] = "DDR",
        [21] = "DDR2",
        [24] = "DDR3",
        [26] = "DDR4",
        [27] = "LPDDR",
        [28] = "LPDDR2",
        [29] = "LPDDR3",
        [30] = "LPDDR4",
        [34] = "DDR5",
        [35] = "LPDDR5",
    };

    public static string? MemoryTypeName(uint? smbiosMemoryType) =>
        smbiosMemoryType is { } code ? MemoryTypes.GetValueOrDefault(code) : null;

    /// <summary>Parses a CIM datetime ("20230515000000.000000+000") to its date part.</summary>
    public static DateOnly? ParseCimDate(string? value) =>
        value is { Length: >= 8 }
        && DateOnly.TryParseExact(value[..8], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date
            : null;

    /// <summary>
    /// NVIDIA's advertised version is the last five digits of the Windows driver version:
    /// "32.0.15.6094" -> "15" + "6094" -> "156094" -> "56094" -> "560.94".
    /// </summary>
    public static string? NvidiaVersionFromWindowsVersion(string? windowsVersion)
    {
        var parts = windowsVersion?.Split('.');
        if (parts is not { Length: 4 } || !parts[2].All(char.IsAsciiDigit) || !parts[3].All(char.IsAsciiDigit))
        {
            return null;
        }

        var digits = parts[2] + parts[3].PadLeft(4, '0');
        if (digits.Length < 5)
        {
            return null;
        }

        var last5 = digits[^5..];
        return $"{last5[..3]}.{last5[3..]}";
    }

    /// <summary>SMBIOS strings are often space-padded; empty means "not reported".</summary>
    public static string? CleanString(object? value) =>
        value is string text && !string.IsNullOrWhiteSpace(text) ? text.Trim() : null;
}
