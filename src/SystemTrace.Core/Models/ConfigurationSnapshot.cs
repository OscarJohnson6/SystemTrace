namespace SystemTrace.Core.Models;

/// <summary>
/// The configuration that matters when comparing stability before and after a change:
/// firmware, memory speed and voltage, and GPU drivers. Captured at a point in time so two
/// snapshots can be diffed.
/// </summary>
public sealed record ConfigurationSnapshot(
    SystemInfo System,
    FirmwareInfo? Firmware,
    IReadOnlyList<MemoryModule> MemoryModules,
    IReadOnlyList<GpuInfo> Gpus);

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
    string? PartNumber);

/// <param name="DriverVersion">The Windows driver version, e.g. "32.0.15.6094".</param>
/// <param name="VendorDriverVersion">The version the vendor advertises, e.g. NVIDIA "560.94", when it can be derived.</param>
public sealed record GpuInfo(
    string? Name,
    string? DriverVersion,
    string? VendorDriverVersion,
    DateOnly? DriverDate);
