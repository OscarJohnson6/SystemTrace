using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using SystemTrace.Core.Interfaces;
using SystemTrace.Core.Models;

namespace SystemTrace.Linux;

[SupportedOSPlatform("linux")]
public sealed class LinuxSystemInfoProvider : ISystemInfoProvider
{
    public async Task<SystemInfo> GetSystemInfoAsync(CancellationToken cancellationToken = default)
    {
        // os-release(5): /etc/os-release takes precedence, /usr/lib/os-release is the fallback.
        var osReleaseText = await ReadOrNullAsync("/etc/os-release", cancellationToken)
            ?? await ReadOrNullAsync("/usr/lib/os-release", cancellationToken);
        var cpuInfoText = await ReadOrNullAsync("/proc/cpuinfo", cancellationToken);
        var memInfoText = await ReadOrNullAsync("/proc/meminfo", cancellationToken);

        var osRelease = osReleaseText is null ? [] : ProcParsers.ParseOsRelease(osReleaseText);

        return new SystemInfo(
            Environment.MachineName,
            await ReadHardwareModelAsync(cancellationToken),
            new OperatingSystemInfo(
                "Linux",
                osRelease.GetValueOrDefault("PRETTY_NAME") ?? osRelease.GetValueOrDefault("NAME"),
                osRelease.GetValueOrDefault("VERSION_ID"),
                // .NET keeps only the digits, which turns "6.18.60+rpt-rpi-2712" into "6.18.60.2712".
                (await ReadOrNullAsync("/proc/sys/kernel/osrelease", cancellationToken))?.Trim() ?? Environment.OSVersion.Version.ToString(),
                RuntimeInformation.OSArchitecture.ToString()),
            new CpuInfo(
                cpuInfoText is null ? null : ProcParsers.ParseCpuModel(cpuInfoText),
                // Not Environment.ProcessorCount alone: a CPU limit lowers that, while the load is measured across all of them.
                cpuInfoText is null ? Environment.ProcessorCount : ProcParsers.CountProcessors(cpuInfoText) ?? Environment.ProcessorCount),
            new MemoryInfo(memInfoText is null ? null : ProcParsers.ParseMemTotalBytes(memInfoText)),
            DateTimeOffset.Now);
    }

    // Single-board computers (Raspberry Pi) describe themselves in the device tree;
    // PCs expose the SMBIOS product name through sysfs instead.
    private static async Task<string?> ReadHardwareModelAsync(CancellationToken cancellationToken)
    {
        var deviceTree = ProcParsers.CleanDeviceTreeString(
            await ReadOrNullAsync("/proc/device-tree/model", cancellationToken));
        if (deviceTree is not null)
        {
            return deviceTree;
        }

        return SmbiosText.DescribeHardware(
            await ReadOrNullAsync("/sys/class/dmi/id/sys_vendor", cancellationToken),
            await ReadOrNullAsync("/sys/class/dmi/id/product_name", cancellationToken),
            await ReadOrNullAsync("/sys/class/dmi/id/board_vendor", cancellationToken),
            await ReadOrNullAsync("/sys/class/dmi/id/board_name", cancellationToken));
    }

    private static Task<string?> ReadOrNullAsync(string path, CancellationToken cancellationToken) =>
        SysFs.ReadOrNullAsync(path, cancellationToken);
}
