using System.Globalization;
using System.Text.RegularExpressions;
using SystemTrace.Core.Models;

namespace SystemTrace.Linux;

/// <summary>Drives and graphics cards, from the kernel's own files.</summary>
internal static partial class LinuxHardware
{
    /// <param name="mounts">/proc/self/mountinfo: which partition is in use where.</param>
    public static IReadOnlyList<DiskInfo> ReadDisks(string sys, string? mounts)
    {
        var mounted = ParseMounts(mounts ?? string.Empty);
        return SysFs.Folders(Path.Combine(sys, "block"))
            .Where(d => Path.Exists(Path.Combine(d, "device")) && !NotADisk().IsMatch(Path.GetFileName(d)))
            .Select(d => (Folder: d, Name: Path.GetFileName(d), Size: Size(d)))
            .Where(d => d.Size is not 0) // A card reader without a card.
            .Select((d, i) => new DiskInfo(
                i,
                SmbiosText.Clean(SysFs.ReadOrNull(Path.Combine(d.Folder, "device/model"))) ?? SmbiosText.Clean(SysFs.ReadOrNull(Path.Combine(d.Folder, "device/name"))),
                d.Size,
                SysFs.Folders(d.Folder).Prepend(d.Folder)
                    .Select(p => SysFs.ReadOrNull(Path.Combine(p, "dev"))?.Trim())
                    .OfType<string>()
                    .SelectMany(p => mounted[p])
                    .Distinct()
                    .Order(StringComparer.Ordinal)
                    .ToList()) { Name = d.Name })
            .ToList();
    }

    /// <summary>Cards that can draw. Others only drive a screen, such as the second one a Raspberry Pi lists.</summary>
    public static IEnumerable<string> GraphicsCards(string sys) =>
        SysFs.Folders(Path.Combine(sys, "class/drm"))
            .Where(c => Card().IsMatch(Path.GetFileName(c)) && SysFs.Folders(Path.Combine(c, "device/drm")).Any(n => Path.GetFileName(n).StartsWith("renderD", StringComparison.Ordinal)));

    /// <param name="kernel">The running kernel's version: most graphics drivers are part of it.</param>
    /// <param name="pciNames">Reads the system's list of PCI devices; only called when there is something to look up.</param>
    public static IReadOnlyList<GpuInfo> ReadGpus(string sys, string? kernel, Func<string?> pciNames)
    {
        var gpus = new List<GpuInfo>();
        foreach (var device in GraphicsCards(sys).Select(c => Path.Combine(c, "device")))
        {
            var driver = DriverLine().Match(SysFs.ReadOrNull(Path.Combine(device, "uevent")) ?? string.Empty) is { Success: true } m ? m.Groups[1].Value : null;
            var version = driver is null ? null : SysFs.ReadOrNull(Path.Combine(sys, "module", driver, "version"))?.Trim();
            var (vendor, id) = (Id(device, "vendor"), Id(device, "device"));
            gpus.Add(new GpuInfo(
                vendor is not null && id is not null ? PciName(vendor, id, pciNames()) : driver == "v3d" ? "VideoCore" : driver,
                driver is null ? null : $"{driver} {version ?? (kernel is null ? string.Empty : $"in Linux {kernel}")}".TrimEnd(),
                null,
                null)
            {
                DedicatedMemoryBytes = ulong.TryParse(SysFs.ReadOrNull(Path.Combine(device, "mem_info_vram_total")), NumberStyles.AllowTrailingWhite, CultureInfo.InvariantCulture, out var vram) ? vram : null,
            });
        }

        return gpus;
    }

    /// <param name="list">pci.ids: a line per maker, then its devices indented by a tab.</param>
    internal static string PciName(string vendor, string device, string? list)
    {
        var maker = vendor switch { "10de" => "NVIDIA", "1002" => "AMD", "8086" => "Intel", _ => $"PCI {vendor}:{device}" };
        var inVendor = false;
        foreach (var line in (list ?? string.Empty).Split('\n'))
        {
            if (line.Length > 0 && line[0] is not ('\t' or '#'))
            {
                inVendor = line.StartsWith(vendor, StringComparison.OrdinalIgnoreCase);
            }
            else if (inVendor && line.StartsWith($"\t{device}  ", StringComparison.OrdinalIgnoreCase))
            {
                // "Navi 23 [Radeon RX 6600]": the name people know is the one in brackets.
                var name = line[7..].Trim();
                return $"{maker} {(name.EndsWith(']') && name.IndexOf('[', StringComparison.Ordinal) is >= 0 and var start ? name[(start + 1)..^1] : name)}";
            }
        }

        return $"{maker} graphics";
    }

    // "25 1 8:2 / / rw,noatime ...": number 3 is the partition, 4 the folder of it that is shown, 5 where.
    private static ILookup<string, string> ParseMounts(string text) =>
        text.Split('\n')
            .Select(l => l.Split(' '))
            // Only whole partitions. Containers show single folders of the PC they run on, which isn't where a drive is.
            .Where(p => p.Length > 5 && p[3] == "/")
            // USB sticks are mounted under the user's name and the stick's own label: personal, and not needed.
            .Where(p => !p[4].StartsWith("/media/", StringComparison.Ordinal) && !p[4].StartsWith("/run/media/", StringComparison.Ordinal))
            .ToLookup(p => p[2], p => p[4].Replace(@"\040", " ", StringComparison.Ordinal));

    // Always counted in 512 bytes, whatever the drive itself uses.
    private static ulong? Size(string disk) =>
        ulong.TryParse(SysFs.ReadOrNull(Path.Combine(disk, "size")), NumberStyles.AllowTrailingWhite, CultureInfo.InvariantCulture, out var sectors) ? sectors * 512 : null;

    private static string? Id(string device, string file) =>
        SysFs.ReadOrNull(Path.Combine(device, file))?.Trim() is { Length: 6 } id && id.StartsWith("0x", StringComparison.Ordinal) ? id[2..] : null;

    // Disc and floppy drives, and the small hidden parts of a memory chip.
    [GeneratedRegex(@"^(sr|fd)\d|^mmcblk\d+(boot|rpmb)")]
    private static partial Regex NotADisk();

    [GeneratedRegex(@"^card\d+$")]
    private static partial Regex Card();

    [GeneratedRegex(@"^DRIVER=(\S+)", RegexOptions.Multiline)]
    private static partial Regex DriverLine();
}
