using System.Runtime.Versioning;
using SystemTrace.Core.Interfaces;
using SystemTrace.Core.Models;

namespace SystemTrace.Linux;

/// <summary>
/// Firmware details come from sysfs without root. Per-module memory details need root
/// (dmidecode reads the raw SMBIOS table), so they are reported as unavailable rather than guessed.
/// </summary>
[SupportedOSPlatform("linux")]
public sealed class LinuxConfigurationProvider : IConfigurationProvider
{
    private readonly LinuxSystemInfoProvider _systemInfo = new();

    public async Task<ConfigurationSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default)
    {
        var system = await _systemInfo.GetSystemInfoAsync(cancellationToken);

        var vendor = SmbiosText.Clean(await ReadOrNullAsync("/sys/class/dmi/id/bios_vendor", cancellationToken));
        var version = SmbiosText.Clean(await ReadOrNullAsync("/sys/class/dmi/id/bios_version", cancellationToken));
        var date = ProcParsers.ParseDmiDate(await ReadOrNullAsync("/sys/class/dmi/id/bios_date", cancellationToken));
        var firmware = vendor is null && version is null && date is null ? null : new FirmwareInfo(vendor, version, date);

        var kernel = (await ReadOrNullAsync("/proc/sys/kernel/osrelease", cancellationToken))?.Trim();
        var mounts = await ReadOrNullAsync("/proc/self/mountinfo", cancellationToken);
        return new ConfigurationSnapshot(system, firmware, [], LinuxHardware.ReadGpus("/sys", kernel, () => SysFs.ReadOrNull("/usr/share/misc/pci.ids")))
        {
            Disks = LinuxHardware.ReadDisks("/sys", mounts),
        };
    }

    private static Task<string?> ReadOrNullAsync(string path, CancellationToken cancellationToken) =>
        SysFs.ReadOrNullAsync(path, cancellationToken);
}
