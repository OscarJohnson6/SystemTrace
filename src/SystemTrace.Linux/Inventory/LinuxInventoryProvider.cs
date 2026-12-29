using System.ComponentModel;
using System.Runtime.Versioning;
using SystemTrace.Core.Interfaces;
using SystemTrace.Core.Models;

namespace SystemTrace.Linux.Inventory;

/// <summary>
/// Collects the inventory for a deep scan: loaded drivers, systemd services, Debian packages and programs started at
/// sign-in. Needs no administrator rights. A part this system doesn't have is reported instead of shown as "none".
/// </summary>
[SupportedOSPlatform("linux")]
public sealed class LinuxInventoryProvider : IInventoryProvider
{
    private const string PackageStatus = "/var/lib/dpkg/status";

    // Not in an ordinary user's search path on Debian, so by full path.
    private static readonly string[] ModinfoPlaces = ["/usr/sbin/modinfo", "/sbin/modinfo", "/usr/bin/modinfo"];

    public bool MarksMicrosoftParts => false;

    public InventorySnapshot Collect(string? systemVersion, IProgress<InventoryProgress>? progress, CancellationToken cancellationToken)
    {
        (InventoryCategory Category, string Description, Func<IEnumerable<InventoryItem>> Read)[] parts =
        [
            (InventoryCategory.Driver, "loaded drivers", () => ReadDrivers(cancellationToken)),
            (InventoryCategory.Service, "services", () => ReadServices(cancellationToken)),
            (InventoryCategory.Program, "installed packages", ReadPackages),
            (InventoryCategory.Startup, "startup entries", ReadStartup),
        ];
        var items = new List<InventoryItem>();
        var problems = new List<string>();
        var unreadable = new List<InventoryCategory>();
        for (var i = 0; i < parts.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (category, description, read) = parts[i];
            progress?.Report(new($"Reading {description} ({i + 1} of {parts.Length})", i, parts.Length));
            try
            {
                items.AddRange(read().ToList());
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
            {
                problems.Add($"Couldn't read {description}: {ex.Message}");
                unreadable.Add(category);
            }
        }

        progress?.Report(new("Inventory collected", parts.Length, parts.Length));
        return new InventorySnapshot(DateTimeOffset.Now, systemVersion, items, problems) { Unreadable = unreadable };
    }

    private static IEnumerable<InventoryItem> ReadDrivers(CancellationToken cancellationToken)
    {
        // Only drivers that can be unloaded have an "initstate"; the rest are part of the kernel itself.
        var loaded = Directory.GetDirectories("/sys/module")
            .Where(m => File.Exists(Path.Combine(m, "initstate"))).Select(m => Path.GetFileName(m)).Order(StringComparer.Ordinal).ToList();
        if (loaded.Count == 0)
        {
            return [];
        }

        // Without it the names are still right, only without descriptions.
        var modinfo = ModinfoPlaces.FirstOrDefault(File.Exists);
        return InventoryParsers.Drivers(loaded, modinfo is null ? string.Empty : Run(modinfo, loaded, cancellationToken).Output);
    }

    private static IEnumerable<InventoryItem> ReadServices(CancellationToken cancellationToken)
    {
        if (!Directory.Exists("/run/systemd/system"))
        {
            throw new IOException("systemd isn't running here.");
        }

        var files = Run("systemctl", ["list-unit-files", "--type=service", "--no-legend", "--no-pager"], cancellationToken);
        var shown = Run("systemctl", ["show", "--type=service", "--all", "--no-pager", "--property=Id,Description,FragmentPath,UnitFileState,SubState", "*"], cancellationToken);
        return files.ExitCode == 0 && shown.ExitCode == 0
            ? InventoryParsers.Services(files.Output, shown.Output)
            : throw new IOException($"systemctl failed: {(files.Errors + shown.Errors).Trim()}");
    }

    private static IEnumerable<InventoryItem> ReadPackages()
    {
        if (!File.Exists(PackageStatus))
        {
            throw new IOException("only Debian's package list (dpkg) can be read so far, and this system has none.");
        }

        return InventoryParsers.Packages(File.ReadAllText(PackageStatus), package =>
            new FileInfo($"/var/lib/dpkg/info/{package}.list") is { Exists: true } list ? DateOnly.FromDateTime(list.LastWriteTime) : null);
    }

    private static IEnumerable<InventoryItem> ReadStartup()
    {
        // A file in the user's own folder replaces the system's file of the same name, for example to switch it off.
        var own = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } folder
            ? folder : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
        return new[] { Path.Combine(own, "autostart"), "/etc/xdg/autostart" }
            .SelectMany(f => SysFs.Files(f, "*.desktop"))
            .DistinctBy(f => Path.GetFileName(f), StringComparer.Ordinal)
            .Select(f => SysFs.ReadOrNull(f) is { } content ? InventoryParsers.Startup(f, content) : null)
            .OfType<InventoryItem>();
    }

    private static (int ExitCode, string Output, string Errors) Run(string program, IEnumerable<string> arguments, CancellationToken cancellationToken) =>
        LinuxCommand.RunAsync(program, arguments, cancellationToken).GetAwaiter().GetResult();
}
