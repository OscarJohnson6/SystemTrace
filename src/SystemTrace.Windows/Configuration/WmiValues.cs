using System.Globalization;

namespace SystemTrace.Windows.Configuration;

/// <summary>Pure conversions for values WMI reports in Windows-specific formats.</summary>
internal static partial class WmiValues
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

    /// <summary>
    /// Parses one Win32_LogicalDiskToPartition link. WMI gives object paths, e.g.
    /// Antecedent: \\PC\root\cimv2:Win32_DiskPartition.DeviceID="Disk #1, Partition #0"
    /// Dependent:  \\PC\root\cimv2:Win32_LogicalDisk.DeviceID="D:"
    /// </summary>
    public static (int Disk, string Letter)? ParseDiskLetterLink(string? antecedent, string? dependent)
    {
        var disk = antecedent is null ? null : DiskNumberPattern().Match(antecedent);
        var letter = dependent is null ? null : DriveLetterPattern().Match(dependent);
        return disk is { Success: true } && letter is { Success: true }
            ? (int.Parse(disk.Groups[1].Value, CultureInfo.InvariantCulture), letter.Groups[1].Value)
            : null;
    }

    /// <summary>
    /// The display driver's "HardwareInformation.qwMemorySize" registry value: a 64-bit size, usually stored as a
    /// QWORD but sometimes as raw bytes. (WMI's AdapterRAM is 32-bit and can't report more than 4 GB.)
    /// </summary>
    public static ulong? RegistryMemorySize(object? value) => value switch
    {
        long size when size > 0 => (ulong)size,
        int size when size > 0 => (ulong)size,
        byte[] { Length: 8 } bytes => BitConverter.ToUInt64(bytes),
        byte[] { Length: 4 } bytes => BitConverter.ToUInt32(bytes),
        _ => null,
    };

    [System.Text.RegularExpressions.GeneratedRegex(@"Disk #(\d+),")]
    private static partial System.Text.RegularExpressions.Regex DiskNumberPattern();

    [System.Text.RegularExpressions.GeneratedRegex(@"DeviceID=""([A-Za-z]:)""")]
    private static partial System.Text.RegularExpressions.Regex DriveLetterPattern();

    /// <summary>
    /// Module serial numbers, with firmware placeholders treated as "not reported": many boards report
    /// "00000000" for every module (verified on a DDR4 desktop), which would make different
    /// modules look identical.
    /// </summary>
    public static string? CleanSerial(object? value) =>
        CleanString(value) is { } serial && !serial.All(c => c == '0') && !serial.Equals("Unknown", StringComparison.OrdinalIgnoreCase)
            ? serial
            : null;

    /// <summary>SMBIOS strings are often space-padded; empty means "not reported".</summary>
    public static string? CleanString(object? value) =>
        value is string text && !string.IsNullOrWhiteSpace(text) ? text.Trim() : null;
}
