namespace SystemTrace.Core.Models;

/// <summary>
/// The configuration that matters when comparing stability before and after a change:
/// firmware, memory speed and voltage, and GPU drivers. Captured at a point in time so two
/// snapshots can be diffed.
/// </summary>
/// <remarks>Fields added later are init properties, so snapshots saved before they existed still load (as empty).</remarks>
public sealed record ConfigurationSnapshot(
    SystemInfo System,
    FirmwareInfo? Firmware,
    IReadOnlyList<MemoryModule> MemoryModules,
    IReadOnlyList<GpuInfo> Gpus)
{
    /// <summary>Physical disks, so recordings can say "Disk 1 (D:) Samsung SSD" instead of just "Disk 1".</summary>
    public IReadOnlyList<DiskInfo> Disks { get; init; } = [];
}

/// <param name="Number">The physical disk number Windows uses (Disk Management, performance counters).</param>
/// <param name="DriveLetters">Volumes on this disk, e.g. ["C:"]; empty for a disk without lettered volumes.</param>
public sealed record DiskInfo(int Number, string? Model, ulong? SizeBytes, IReadOnlyList<string> DriveLetters);

public sealed record FirmwareInfo(
    string? Vendor,
    string? Version,
    DateOnly? ReleaseDate);

/// <param name="Slot">The board's label for the slot, e.g. "DIMM_A2".</param>
/// <param name="MemoryType">e.g. "DDR4", or null if the firmware reports an unrecognized type.</param>
/// <param name="SmbiosSpeedMts">
/// The SMBIOS "Speed" field in MT/s. Nominally the module's maximum, but some boards report the current
/// speed instead (verified on a DDR4 desktop: it followed XMP from 3600 to 2133), so it is not a rating.
/// </param>
/// <param name="ConfiguredSpeedMts">The speed the memory is running at, in MT/s.</param>
/// <param name="ConfiguredVoltageMillivolts">
/// The configured voltage as reported by SMBIOS. Some boards report the module's default (1200 mV for DDR4)
/// even when XMP applies a higher one (verified: unchanged at 1200 mV with XMP on and off), so it is reported, not measured.
/// </param>
public sealed record MemoryModule(
    string? Slot,
    string? MemoryType,
    ulong? CapacityBytes,
    uint? SmbiosSpeedMts,
    uint? ConfiguredSpeedMts,
    uint? ConfiguredVoltageMillivolts,
    string? Manufacturer,
    string? PartNumber)
{
    /// <summary>Tells identical modules apart, so history shows which physical stick was installed when.</summary>
    public string? SerialNumber { get; init; }
}

/// <param name="DriverVersion">The Windows driver version, e.g. "32.0.15.6094".</param>
/// <param name="VendorDriverVersion">The version the vendor advertises, e.g. NVIDIA "560.94", when it can be derived.</param>
public sealed record GpuInfo(
    string? Name,
    string? DriverVersion,
    string? VendorDriverVersion,
    DateOnly? DriverDate)
{
    /// <summary>Total dedicated VRAM, so "7.7 GiB in use" can be read as "7.7 of 8 GiB".</summary>
    public ulong? DedicatedMemoryBytes { get; init; }
}
