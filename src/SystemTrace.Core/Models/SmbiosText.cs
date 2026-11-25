namespace SystemTrace.Core.Models;

/// <summary>
/// Helpers for SMBIOS/DMI strings, which board vendors frequently leave as template
/// placeholders. Shared because Windows (registry) and Linux (sysfs) read the same tables.
/// </summary>
public static class SmbiosText
{
    private static readonly string[] Placeholders =
    [
        "System Product Name",
        "System manufacturer",
        "System Version",
        "To Be Filled By O.E.M.",
        "Default string",
        "Not Applicable",
        "O.E.M.",
    ];

    /// <summary>Returns the trimmed value, or null if it is empty or a known placeholder.</summary>
    public static string? Clean(string? value)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return null;
        }

        return Placeholders.Any(p => string.Equals(p, trimmed, StringComparison.OrdinalIgnoreCase)) ? null : trimmed;
    }

    /// <summary>
    /// Builds a "Vendor Product" description, preferring the system product and falling
    /// back to the motherboard when the system product is a placeholder (typical of custom-built PCs).
    /// </summary>
    public static string? DescribeHardware(string? systemVendor, string? systemProduct, string? boardVendor, string? boardProduct)
    {
        var (vendor, product) = Clean(systemProduct) is { } system
            ? (Clean(systemVendor), system)
            : (Clean(boardVendor) ?? Clean(systemVendor), Clean(boardProduct));

        return (vendor, product) switch
        {
            (null, null) => null,
            (null, _) => product,
            (_, null) => vendor,
            _ => $"{vendor} {product}",
        };
    }
}
