using System.Runtime.Versioning;
using SystemTrace.Core.Interfaces;
using SystemTrace.Core.Models;

namespace SystemTrace.Linux;

/// <summary>
/// Firmware details come from sysfs without root. Per-module memory details need root
/// (dmidecode reads the raw SMBIOS table) and GPU drivers vary by vendor, so both are reported
/// as unavailable for now rather than guessed.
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

        return new ConfigurationSnapshot(system, firmware, [], []);
    }

    private static Task<string?> ReadOrNullAsync(string path, CancellationToken cancellationToken) =>
        SysFs.ReadOrNullAsync(path, cancellationToken);
}
