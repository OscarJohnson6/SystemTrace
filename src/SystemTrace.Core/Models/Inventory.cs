namespace SystemTrace.Core.Models;

public enum InventoryCategory
{
    /// <summary>Kernel drivers: code running inside Windows itself, where a fault is a crash.</summary>
    Driver,

    /// <summary>Installed programs, as listed in Windows' "Installed apps".</summary>
    Program,

    /// <summary>Installed Windows updates (KB numbers). No longer collected: Windows lists only a few here; see the Changes timeline.</summary>
    WindowsUpdate,

    /// <summary>Windows services (background programs), not including drivers.</summary>
    Service,

    /// <summary>Programs set to start when you sign in.</summary>
    Startup,
}

/// <summary>One thing installed on the system at the time of a scan.</summary>
/// <param name="Key">What identifies it across scans: a driver's or service's name, a program's name, a KB number.</param>
/// <param name="Version">File or product version, when known. A different version in a later scan is a change.</param>
/// <param name="Date">Install date or file date, as Windows reports it.</param>
/// <param name="Setting">How it's configured, e.g. a service's start mode. A different setting is a change too.</param>
/// <param name="State">How it was at scan time, e.g. "Running". Not compared: it changes all the time.</param>
public sealed record InventoryItem(
    InventoryCategory Category,
    string Key,
    string Name,
    string? Version,
    string? Publisher,
    DateOnly? Date,
    string? Path,
    string? Setting,
    string? State)
{
    /// <summary>Published by Microsoft: part of Windows, updated by Windows Update along with everything else.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsMicrosoft => Publisher?.Contains("Microsoft", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>Size on disk: a driver's file, or the size a program reports for itself (often missing or approximate).</summary>
    public long? SizeBytes { get; init; }
}

/// <summary>
/// The system as it was at one moment: drivers, programs, updates, services and startup entries. Saved scans form
/// an archive, so "what was installed on Nov 3?" has an answer even after things are updated or removed.
/// </summary>
/// <param name="WindowsVersion">The system's version, e.g. "Windows 11 Home 26H2 (build 26300.10075)". Named before Linux had scans; saved and exported files use the name.</param>
/// <param name="Problems">Parts that couldn't be read and why, so a missing category isn't mistaken for "none installed".</param>
public sealed record InventorySnapshot(
    DateTimeOffset TakenAt,
    string? WindowsVersion,
    IReadOnlyList<InventoryItem> Items,
    IReadOnlyList<string> Problems)
{
    /// <summary>Categories that couldn't be read at all; comparisons leave them out instead of reporting everything removed.</summary>
    public IReadOnlyList<InventoryCategory> Unreadable { get; init; } = [];
}

public enum InventoryChangeKind
{
    Added,
    Removed,
    Changed,
}

/// <summary>One difference between two scans.</summary>
/// <param name="Before">The item in the older scan; null when added.</param>
/// <param name="After">The item in the newer scan; null when removed.</param>
public sealed record InventoryDifference(InventoryCategory Category, InventoryChangeKind Kind, InventoryItem? Before, InventoryItem? After)
{
    public InventoryItem Item => After ?? Before!;
}
