using System.Management;
using System.Runtime.Versioning;
using SystemTrace.Core.Interfaces;
using SystemTrace.Core.Models;

namespace SystemTrace.Windows.Configuration;

/// <summary>Reads firmware, memory and GPU configuration through WMI. Needs no administrator rights.</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsConfigurationProvider : IConfigurationProvider
{
    private readonly WindowsSystemInfoProvider _systemInfo = new();

    public async Task<ConfigurationSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default)
    {
        var system = await _systemInfo.GetSystemInfoAsync(cancellationToken);

        // WMI queries are synchronous COM calls and can take a second or two; keep them off the caller's thread.
        return await Task.Run(
            () => new ConfigurationSnapshot(system, ReadFirmware(), ReadMemoryModules(), ReadGpus()),
            cancellationToken);
    }

    private static FirmwareInfo? ReadFirmware() =>
        Query(
            "SELECT Manufacturer, SMBIOSBIOSVersion, ReleaseDate FROM Win32_BIOS",
            o => new FirmwareInfo(
                WmiValues.CleanString(o["Manufacturer"]),
                WmiValues.CleanString(o["SMBIOSBIOSVersion"]),
                WmiValues.ParseCimDate(o["ReleaseDate"] as string)))
            .FirstOrDefault();

    private static List<MemoryModule> ReadMemoryModules() =>
        Query(
            "SELECT DeviceLocator, SMBIOSMemoryType, Capacity, Speed, ConfiguredClockSpeed, ConfiguredVoltage, Manufacturer, PartNumber FROM Win32_PhysicalMemory",
            o => new MemoryModule(
                WmiValues.CleanString(o["DeviceLocator"]),
                WmiValues.MemoryTypeName(o["SMBIOSMemoryType"] as uint?),
                o["Capacity"] as ulong?,
                // Despite the "ClockSpeed" naming, Windows reports the data rate (MT/s), e.g. 3600 for DDR4-3600.
                NullIfZero(o["Speed"] as uint?),
                NullIfZero(o["ConfiguredClockSpeed"] as uint?),
                NullIfZero(o["ConfiguredVoltage"] as uint?),
                WmiValues.CleanString(o["Manufacturer"]),
                WmiValues.CleanString(o["PartNumber"])));

    private static List<GpuInfo> ReadGpus() =>
        Query(
            "SELECT Name, DriverVersion, DriverDate FROM Win32_VideoController",
            o =>
            {
                var name = WmiValues.CleanString(o["Name"]);
                var driverVersion = WmiValues.CleanString(o["DriverVersion"]);
                var vendorVersion = name?.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) == true
                    ? WmiValues.NvidiaVersionFromWindowsVersion(driverVersion)
                    : null;
                return new GpuInfo(name, driverVersion, vendorVersion, WmiValues.ParseCimDate(o["DriverDate"] as string));
            });

    // Maps each result while it is alive, then disposes it: WMI objects wrap COM resources.
    private static List<T> Query<T>(string wql, Func<ManagementBaseObject, T> map)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(wql);
            using var results = searcher.Get();
            var mapped = new List<T>();
            foreach (var result in results)
            {
                using (result)
                {
                    mapped.Add(map(result));
                }
            }

            return mapped;
        }
        catch (ManagementException)
        {
            // A broken or restricted WMI class means "unavailable", not a failed snapshot.
            return [];
        }
    }

    private static uint? NullIfZero(uint? value) => value is 0 ? null : value;
}
