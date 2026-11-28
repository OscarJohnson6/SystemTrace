using System.Diagnostics;
using System.Globalization;
using System.Management;
using System.Runtime.Versioning;
using Microsoft.Win32;
using SystemTrace.Core.Models;

namespace SystemTrace.Windows.Inventory;

/// <summary>
/// Collects the inventory for a deep scan: drivers (with file versions), installed programs, Windows updates,
/// services and startup entries. Needs no administrator rights. Each part is read independently, so one that
/// fails is reported in the snapshot's problems instead of stopping the scan.
/// </summary>
[SupportedOSPlatform("windows")]
public static class WindowsInventoryProvider
{
    public static readonly IReadOnlyList<(InventoryCategory Category, string Description)> Parts =
    [
        (InventoryCategory.Driver, "drivers and their file versions"),
        (InventoryCategory.Service, "services"),
        (InventoryCategory.Program, "installed programs"),
        (InventoryCategory.WindowsUpdate, "Windows updates"),
        (InventoryCategory.Startup, "startup entries"),
    ];

    /// <param name="progress">Reports (what it's reading, parts done, parts total).</param>
    public static InventorySnapshot Collect(string? windowsVersion, IProgress<(string Step, int Done, int Total)>? progress, CancellationToken cancellationToken)
    {
        var items = new List<InventoryItem>();
        var problems = new List<string>();
        var unreadable = new List<InventoryCategory>();
        for (var i = 0; i < Parts.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (category, description) = Parts[i];
            progress?.Report(($"Reading {description} ({i + 1} of {Parts.Count})", i, Parts.Count));
            try
            {
                items.AddRange(category switch
                {
                    InventoryCategory.Driver => ReadDrivers(),
                    InventoryCategory.Service => ReadServices(),
                    InventoryCategory.Program => ReadPrograms(),
                    InventoryCategory.WindowsUpdate => ReadUpdates(),
                    _ => ReadStartup(),
                });
            }
            catch (Exception ex) when (ex is ManagementException or UnauthorizedAccessException or IOException or System.Runtime.InteropServices.COMException)
            {
                problems.Add($"Couldn't read {description}: {ex.Message}");
                unreadable.Add(category);
            }
        }

        progress?.Report(("Inventory collected", Parts.Count, Parts.Count));
        return new InventorySnapshot(DateTimeOffset.Now, windowsVersion, items, problems) { Unreadable = unreadable };
    }

    private static List<InventoryItem> ReadDrivers() =>
        Query("SELECT Name, DisplayName, PathName, StartMode, State FROM Win32_SystemDriver", o =>
        {
            var name = o["Name"] as string ?? "?";
            var path = InventoryPaths.ResolveDriver(o["PathName"] as string);
            var file = FileDetails(path);
            return new InventoryItem(
                InventoryCategory.Driver, name, Display(o["DisplayName"], name), file.Version, file.Company, file.Date, path,
                o["StartMode"] as string, o["State"] as string);
        });

    // Version is left out for services: most run inside svchost.exe, whose version changes with every Windows update.
    private static List<InventoryItem> ReadServices() =>
        Query("SELECT Name, DisplayName, PathName, StartMode, State FROM Win32_Service", o =>
        {
            var name = o["Name"] as string ?? "?";
            var command = o["PathName"] as string;
            var file = FileDetails(InventoryPaths.ExecutableOf(command));
            return new InventoryItem(
                InventoryCategory.Service, name, Display(o["DisplayName"], name), null, file.Company, null, command?.Trim(),
                o["StartMode"] as string, o["State"] as string);
        });

    private static IEnumerable<InventoryItem> ReadPrograms()
    {
        const string Uninstall = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";
        var roots = new[]
        {
            (Registry.LocalMachine, RegistryView.Registry64),
            (Registry.LocalMachine, RegistryView.Registry32),
            (Registry.CurrentUser, RegistryView.Registry64),
        };

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (hive, view) in roots)
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive == Registry.LocalMachine ? RegistryHive.LocalMachine : RegistryHive.CurrentUser, view);
            using var key = baseKey.OpenSubKey(Uninstall);
            foreach (var subName in key?.GetSubKeyNames() ?? [])
            {
                using var entry = key!.OpenSubKey(subName);
                // Hidden components and patches aren't what "Installed apps" shows either.
                if (entry?.GetValue("DisplayName") is not string name
                    || string.IsNullOrWhiteSpace(name)
                    || entry.GetValue("SystemComponent") is 1
                    || entry.GetValue("ParentKeyName") is string
                    || !seen.Add(name.Trim()))
                {
                    continue;
                }

                yield return new InventoryItem(
                    InventoryCategory.Program,
                    name.Trim(),
                    name.Trim(),
                    (entry.GetValue("DisplayVersion") as string)?.Trim(),
                    (entry.GetValue("Publisher") as string)?.Trim(),
                    InventoryPaths.ParseInstallDate(entry.GetValue("InstallDate") as string),
                    (entry.GetValue("InstallLocation") as string)?.Trim() is { Length: > 0 } location ? location : null,
                    null,
                    null);
            }
        }
    }

    private static List<InventoryItem> ReadUpdates() =>
        Query("SELECT HotFixID, Description, InstalledOn FROM Win32_QuickFixEngineering", o =>
        {
            var id = o["HotFixID"] as string ?? "?";
            return new InventoryItem(
                InventoryCategory.WindowsUpdate, id, $"{id} ({o["Description"] as string ?? "Update"})", null, "Microsoft",
                InventoryPaths.ParseQuickFixDate(o["InstalledOn"] as string), null, null, null);
        });

    private static List<InventoryItem> ReadStartup()
    {
        var items = new List<InventoryItem>();
        void RunKey(RegistryHive hive, RegistryView view, string path, string where)
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, view);
            using var key = baseKey.OpenSubKey(path);
            foreach (var name in key?.GetValueNames() ?? [])
            {
                var command = key!.GetValue(name) as string;
                var file = FileDetails(InventoryPaths.ExecutableOf(command));
                items.Add(new InventoryItem(InventoryCategory.Startup, $"{where}\\{name}", name, null, file.Company, null, command, where, null));
            }
        }

        RunKey(RegistryHive.LocalMachine, RegistryView.Registry64, @"Software\Microsoft\Windows\CurrentVersion\Run", "Run (all users)");
        RunKey(RegistryHive.LocalMachine, RegistryView.Registry32, @"Software\Microsoft\Windows\CurrentVersion\Run", "Run (all users, 32-bit)");
        RunKey(RegistryHive.CurrentUser, RegistryView.Registry64, @"Software\Microsoft\Windows\CurrentVersion\Run", "Run (this user)");

        foreach (var (folder, where) in new[]
        {
            (Environment.SpecialFolder.Startup, "Startup folder (this user)"),
            (Environment.SpecialFolder.CommonStartup, "Startup folder (all users)"),
        })
        {
            var path = Environment.GetFolderPath(folder);
            if (Directory.Exists(path))
            {
                items.AddRange(Directory.GetFiles(path)
                    .Where(f => !f.EndsWith("desktop.ini", StringComparison.OrdinalIgnoreCase))
                    .Select(f => new InventoryItem(
                        InventoryCategory.Startup, $"{where}\\{Path.GetFileName(f)}", Path.GetFileNameWithoutExtension(f), null, null, null, f, where, null)));
            }
        }

        return items;
    }

    private sealed record FileFacts(string? Version, string? Company, DateOnly? Date);

    private static FileFacts FileDetails(string? path)
    {
        if (path is null || !File.Exists(path))
        {
            return new FileFacts(null, null, null);
        }

        try
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            var version = info.FileMajorPart + info.FileMinorPart + info.FileBuildPart + info.FilePrivatePart > 0
                ? string.Create(CultureInfo.InvariantCulture, $"{info.FileMajorPart}.{info.FileMinorPart}.{info.FileBuildPart}.{info.FilePrivatePart}")
                : info.FileVersion?.Trim();
            return new FileFacts(version, info.CompanyName?.Trim() is { Length: > 0 } company ? company : null, DateOnly.FromDateTime(File.GetLastWriteTime(path)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new FileFacts(null, null, null);
        }
    }

    private static string Display(object? displayName, string fallback) =>
        displayName is string text && !string.IsNullOrWhiteSpace(text) ? text.Trim() : fallback;

    private static List<InventoryItem> Query(string wql, Func<ManagementBaseObject, InventoryItem> map)
    {
        using var searcher = new ManagementObjectSearcher(wql);
        using var results = searcher.Get();
        return results.Cast<ManagementBaseObject>().Select(o =>
        {
            using (o)
            {
                return map(o);
            }
        }).ToList();
    }
}
