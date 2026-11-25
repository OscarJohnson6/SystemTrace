using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;
using SystemTrace.Core.Interfaces;
using SystemTrace.Core.Models;
using SystemTrace.Windows.Interop;

namespace SystemTrace.Windows;

[SupportedOSPlatform("windows")]
public sealed class WindowsSystemInfoProvider : ISystemInfoProvider
{
    // Build 22000 was the first Windows 11 release.
    private const int FirstWindows11Build = 22000;

    public Task<SystemInfo> GetSystemInfoAsync(CancellationToken cancellationToken = default)
    {
        var info = new SystemInfo(
            Environment.MachineName,
            ReadHardwareModel(),
            ReadOperatingSystem(),
            new CpuInfo(ReadCpuModel(), Environment.ProcessorCount),
            new MemoryInfo(ReadTotalPhysicalMemory()),
            DateTimeOffset.Now);

        return Task.FromResult(info);
    }

    private static OperatingSystemInfo ReadOperatingSystem()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
        var productName = key?.GetValue("ProductName") as string;
        var displayVersion = key?.GetValue("DisplayVersion") as string;
        var revision = key?.GetValue("UBR") as int?;
        var kernel = Environment.OSVersion.Version;

        // Microsoft never updated ProductName for Windows 11; it still reads "Windows 10 ...".
        if (productName is not null && kernel.Build >= FirstWindows11Build)
        {
            productName = productName.Replace("Windows 10", "Windows 11", StringComparison.Ordinal);
        }

        var build = revision is null ? $"{kernel.Build}" : $"{kernel.Build}.{revision}";
        var version = displayVersion is null ? $"build {build}" : $"{displayVersion} (build {build})";

        return new OperatingSystemInfo(
            "Windows",
            productName,
            version,
            kernel.ToString(),
            RuntimeInformation.OSArchitecture.ToString());
    }

    private static string? ReadCpuModel()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
        return (key?.GetValue("ProcessorNameString") as string)?.Trim();
    }

    private static string? ReadHardwareModel()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
        return SmbiosText.DescribeHardware(
            key?.GetValue("SystemManufacturer") as string,
            key?.GetValue("SystemProductName") as string,
            key?.GetValue("BaseBoardManufacturer") as string,
            key?.GetValue("BaseBoardProduct") as string);
    }

    private static ulong? ReadTotalPhysicalMemory()
    {
        var status = new Kernel32.MemoryStatusEx { Length = (uint)Marshal.SizeOf<Kernel32.MemoryStatusEx>() };
        return Kernel32.GlobalMemoryStatusEx(ref status) ? status.TotalPhys : null;
    }
}
