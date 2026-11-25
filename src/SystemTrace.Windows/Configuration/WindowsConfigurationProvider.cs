using System.Management;
using Microsoft.Win32;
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
            () => new ConfigurationSnapshot(system, ReadFirmware(), ReadMemoryModules(), ReadGpus()) { Disks = ReadDisks() },
            cancellationToken);
    }

    private static List<DiskInfo> ReadDisks()
    {
        var letters = Query(
                "SELECT Antecedent, Dependent FROM Win32_LogicalDiskToPartition",
                o => WmiValues.ParseDiskLetterLink(o["Antecedent"] as string, o["Dependent"] as string))
            .OfType<(int Disk, string Letter)>()
            .ToLookup(link => link.Disk, link => link.Letter);

        return Query(
                "SELECT Index, Model, Size FROM Win32_DiskDrive",
                o => o["Index"] is uint index
                    ? new DiskInfo((int)index, WmiValues.CleanString(o["Model"]), o["Size"] as ulong?, letters[(int)index].Order().ToList())
                    : null)
            .OfType<DiskInfo>()
            .OrderBy(d => d.Number)
            .ToList();
    }

    // The display adapter class key; each numbered subkey ("0000", "0001", ...) is one adapter's driver settings.
    private const string DisplayClassKey = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";

    /// <summary>Total VRAM per adapter name, from the driver's registry key. Missing or unreadable keys are skipped.</summary>
    private static Dictionary<string, ulong> ReadVideoMemorySizes()
    {
        var sizes = new Dictionary<string, ulong>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var adapters = Registry.LocalMachine.OpenSubKey(DisplayClassKey);
            foreach (var name in adapters?.GetSubKeyNames().Where(n => n.All(char.IsAsciiDigit)) ?? [])
            {
                try
                {
                    using var adapter = adapters!.OpenSubKey(name);
                    if (adapter?.GetValue("DriverDesc") is string description
                        && WmiValues.RegistryMemorySize(adapter.GetValue("HardwareInformation.qwMemorySize")) is { } size)
                    {
                        sizes[description] = size;
                    }
                }
                catch (System.Security.SecurityException)
                {
                    // Some adapter subkeys are restricted; their size is simply unknown.
                }
            }
        }
        catch (System.Security.SecurityException)
        {
        }

        return sizes;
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
            "SELECT DeviceLocator, SMBIOSMemoryType, Capacity, Speed, ConfiguredClockSpeed, ConfiguredVoltage, Manufacturer, PartNumber, SerialNumber FROM Win32_PhysicalMemory",
            o => new MemoryModule(
                WmiValues.CleanString(o["DeviceLocator"]),
                WmiValues.MemoryTypeName(o["SMBIOSMemoryType"] as uint?),
                o["Capacity"] as ulong?,
                // Despite the "ClockSpeed" naming, Windows reports the data rate (MT/s), e.g. 3600 for DDR4-3600.
                NullIfZero(o["Speed"] as uint?),
                NullIfZero(o["ConfiguredClockSpeed"] as uint?),
                NullIfZero(o["ConfiguredVoltage"] as uint?),
                WmiValues.CleanString(o["Manufacturer"]),
                WmiValues.CleanString(o["PartNumber"]))
            {
                SerialNumber = WmiValues.CleanSerial(o["SerialNumber"]),
            });

    private static List<GpuInfo> ReadGpus()
    {
        var memorySizes = ReadVideoMemorySizes();
        return Query(
            "SELECT Name, DriverVersion, DriverDate FROM Win32_VideoController",
            o =>
            {
                var name = WmiValues.CleanString(o["Name"]);
                var driverVersion = WmiValues.CleanString(o["DriverVersion"]);
                var vendorVersion = name?.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) == true
                    ? WmiValues.NvidiaVersionFromWindowsVersion(driverVersion)
                    : null;
                return new GpuInfo(name, driverVersion, vendorVersion, WmiValues.ParseCimDate(o["DriverDate"] as string))
                {
                    DedicatedMemoryBytes = name is null ? null : memorySizes.GetValueOrDefault(name) is var size and > 0 ? size : null,
                };
            });
    }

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
