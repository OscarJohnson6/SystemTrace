using System.Globalization;
using System.Text.RegularExpressions;
using SystemTrace.Core.Models;

namespace SystemTrace.Linux.Inventory;

/// <summary>Turns the text of Linux's own lists into inventory items. No files or programs, so it's tested on any system.</summary>
internal static partial class InventoryParsers
{
    /// <summary>Installed packages in Debian's /var/lib/dpkg/status: blocks of "Field: value" lines with an empty line between.</summary>
    /// <param name="installedOn">When a package, named as dpkg names its files, was installed or last updated.</param>
    public static IEnumerable<InventoryItem> Packages(string status, Func<string, DateOnly?> installedOn)
    {
        foreach (var fields in Blocks(status, ": "))
        {
            // Removed packages stay listed as "deinstall ok config-files".
            if (fields.GetValueOrDefault("Status")?.EndsWith(" installed", StringComparison.Ordinal) != true
                || fields.GetValueOrDefault("Package") is not { } name)
            {
                continue;
            }

            var withArchitecture = $"{name}:{fields.GetValueOrDefault("Architecture")}";
            yield return new InventoryItem(
                InventoryCategory.Program, withArchitecture, name, fields.GetValueOrDefault("Version"), WithoutAddress(fields.GetValueOrDefault("Maintainer")),
                installedOn(name) ?? installedOn(withArchitecture), null, null, null)
            {
                SizeBytes = long.TryParse(fields.GetValueOrDefault("Installed-Size"), NumberStyles.None, CultureInfo.InvariantCulture, out var kib) ? kib * 1024 : null,
            };
        }
    }

    /// <summary>Services from "systemctl list-unit-files" (all that exist) and "systemctl show" (those systemd has loaded).</summary>
    public static IEnumerable<InventoryItem> Services(string unitFiles, string shown)
    {
        var loaded = Blocks(shown, "=").Where(b => b.ContainsKey("Id")).GroupBy(b => b["Id"], StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var settings = unitFiles.Split('\n')
            .Select(l => l.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            // "name@.service" is only a template; its running copies are in the other list.
            .Where(p => p.Length >= 2 && !p[0].Contains("@.", StringComparison.Ordinal))
            .GroupBy(p => p[0], StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First()[1], StringComparer.Ordinal);

        // systemd also remembers services that something mentions but nobody installed; those have no file.
        var names = settings.Keys.Union(loaded.Where(l => l.Value.GetValueOrDefault("FragmentPath") is { Length: > 0 }).Select(l => l.Key), StringComparer.Ordinal);
        foreach (var name in names)
        {
            var unit = loaded.GetValueOrDefault(name);
            var description = unit?.GetValueOrDefault("Description");
            yield return new InventoryItem(
                InventoryCategory.Service, name, string.IsNullOrEmpty(description) || description == name ? name : $"{description} ({name})", null, null, null,
                unit?.GetValueOrDefault("FragmentPath") is { Length: > 0 } path ? path : null,
                settings.GetValueOrDefault(name) ?? (unit?.GetValueOrDefault("UnitFileState") is { Length: > 0 } state ? state : null),
                unit?.GetValueOrDefault("SubState") == "running" ? "Running" : "Stopped");
        }
    }

    /// <summary>Loaded drivers (kernel modules), with what "modinfo" says about each.</summary>
    public static IEnumerable<InventoryItem> Drivers(IEnumerable<string> loaded, string modinfo)
    {
        var details = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        Dictionary<string, string>? current = null;
        foreach (var line in modinfo.Split('\n'))
        {
            var colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0)
            {
                continue;
            }

            var (field, value) = (line[..colon], line[(colon + 1)..].Trim());
            if (field == "filename")
            {
                current = new(StringComparer.Ordinal);
                details[ModuleName(value)] = current;
            }

            current?.TryAdd(field, value);
        }

        foreach (var name in loaded)
        {
            var about = details.GetValueOrDefault(name);
            var description = about?.GetValueOrDefault("description");
            yield return new InventoryItem(
                InventoryCategory.Driver, name, string.IsNullOrEmpty(description) ? name : $"{description} ({name})",
                about?.GetValueOrDefault("version"), null, null, about?.GetValueOrDefault("filename") is { } file ? WithoutKernel(file) : null, null, "Running");
        }
    }

    /// <summary>A program started at sign-in, from its .desktop file; null if the file switches it off.</summary>
    public static InventoryItem? Startup(string path, string content)
    {
        var section = content.Split('\n').SkipWhile(l => l.Trim() != "[Desktop Entry]").Skip(1).TakeWhile(l => !l.StartsWith('['));
        var fields = section.Select(l => l.Split('=', 2)).Where(p => p.Length == 2)
            .GroupBy(p => p[0].Trim(), StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First()[1].Trim(), StringComparer.Ordinal);
        return fields.GetValueOrDefault("Hidden") == "true" || !fields.TryGetValue("Exec", out var command)
            ? null
            : new InventoryItem(InventoryCategory.Startup, path, fields.GetValueOrDefault("Name") ?? path, null, null, null, command, null, null);
    }

    /// <summary>
    /// "/lib/modules/6.12.1/kernel/drivers/x.ko.xz" → "kernel/drivers/x.ko.xz". The folder is named after the kernel, so
    /// with it one kernel update would look like every driver had moved.
    /// </summary>
    private static string WithoutKernel(string file) => KernelFolder().Replace(file, string.Empty);

    // The file may be called "snd-pcm.ko.xz" while the module is "snd_pcm".
    private static string ModuleName(string file) => file[(file.LastIndexOf('/') + 1)..].Split('.')[0].Replace('-', '_');

    // "Debian X Team <address>": the address is noise here, and sometimes a person's.
    private static string? WithoutAddress(string? maintainer) =>
        maintainer?.Split('<')[0].Trim().Trim('"') is { Length: > 0 } name ? name : null;

    private static IEnumerable<Dictionary<string, string>> Blocks(string text, string separator)
    {
        var block = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in text.Split('\n').Append(string.Empty))
        {
            if (line.Length == 0)
            {
                if (block.Count > 0)
                {
                    yield return block;
                    block = new(StringComparer.Ordinal);
                }
            }
            else if (line[0] != ' ' && line.IndexOf(separator, StringComparison.Ordinal) is > 0 and var at)
            {
                block.TryAdd(line[..at], line[(at + separator.Length)..].Trim());
            }
        }
    }

    [GeneratedRegex("^(/usr)?/lib/modules/[^/]+/")]
    private static partial Regex KernelFolder();
}
