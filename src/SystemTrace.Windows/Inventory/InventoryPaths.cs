using System.Globalization;

namespace SystemTrace.Windows.Inventory;

/// <summary>Turns the many ways Windows writes driver and program paths into real file paths and dates.</summary>
internal static class InventoryPaths
{
    /// <summary>
    /// Driver paths come as "C:\WINDOWS\system32\drivers\x.sys", "\??\C:\...", "\SystemRoot\System32\drivers\x.sys"
    /// or "system32\drivers\x.sys" (relative to the Windows folder).
    /// </summary>
    public static string? ResolveDriver(string? path, string? windowsFolder = null)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        windowsFolder ??= Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var p = path.Trim().Trim('"');
        if (p.StartsWith(@"\??\", StringComparison.Ordinal))
        {
            return p[4..];
        }

        if (p.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase))
        {
            return Path.Combine(windowsFolder, p[@"\SystemRoot\".Length..]);
        }

        if (p.StartsWith(@"system32\", StringComparison.OrdinalIgnoreCase))
        {
            return Path.Combine(windowsFolder, p);
        }

        return p;
    }

    /// <summary>
    /// The program file in a command line: "\"C:\Program Files\A\a.exe\" --flag" or "C:\WINDOWS\system32\svchost.exe -k netsvcs".
    /// Unquoted paths may contain spaces, so it's cut after the first ".exe".
    /// </summary>
    public static string? ExecutableOf(string? command)
    {
        if (string.IsNullOrWhiteSpace(command))
        {
            return null;
        }

        var c = command.Trim();
        if (c.StartsWith('"'))
        {
            var end = c.IndexOf('"', 1);
            return end > 1 ? c[1..end] : null;
        }

        var exe = c.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return exe > 0 ? c[..(exe + 4)] : c;
    }

    /// <summary>Uninstall entries store InstallDate as "yyyyMMdd".</summary>
    public static DateOnly? ParseInstallDate(string? text) =>
        DateOnly.TryParseExact(text?.Trim(), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;

    /// <summary>Win32_QuickFixEngineering.InstalledOn is "M/d/yyyy" regardless of the system's language.</summary>
    public static DateOnly? ParseQuickFixDate(string? text) =>
        DateOnly.TryParseExact(text?.Trim(), ["M/d/yyyy", "MM/dd/yyyy", "yyyyMMdd"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date
            : null;
}
