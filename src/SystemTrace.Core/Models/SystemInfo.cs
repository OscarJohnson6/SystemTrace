namespace SystemTrace.Core.Models;

// Convention for every model in SystemTrace: a null value means "the platform did not
// report this", never "zero" or "unknown but guessed". Consumers display it as Unavailable.

/// <summary>A point-in-time identification of the machine being diagnosed.</summary>
public sealed record SystemInfo(
    string MachineName,
    string? HardwareModel,
    OperatingSystemInfo OperatingSystem,
    CpuInfo Cpu,
    MemoryInfo Memory,
    DateTimeOffset CollectedAt);

/// <param name="Family">"Windows" or "Linux".</param>
/// <param name="Name">Human-readable product name, e.g. "Windows 11 Home" or "Debian GNU/Linux 12 (bookworm)".</param>
/// <param name="Version">Release identifier as the OS itself reports it, e.g. "25H2 (build 26300.1234)" or "12".</param>
/// <param name="KernelVersion">NT kernel version on Windows, Linux kernel release on Linux.</param>
/// <param name="Architecture">OS architecture, e.g. "X64" or "Arm64".</param>
public sealed record OperatingSystemInfo(
    string Family,
    string? Name,
    string? Version,
    string KernelVersion,
    string Architecture);

public sealed record CpuInfo(
    string? Model,
    int LogicalProcessorCount);

/// <param name="TotalPhysicalBytes">Physical memory usable by the OS (slightly less than installed RAM).</param>
public sealed record MemoryInfo(
    ulong? TotalPhysicalBytes);
