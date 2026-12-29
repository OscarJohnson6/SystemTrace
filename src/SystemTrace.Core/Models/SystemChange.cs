namespace SystemTrace.Core.Models;

public enum ChangeType
{
    /// <summary>A Windows update: cumulative, security, .NET, Defender definitions, Store app updates.</summary>
    WindowsUpdate,

    /// <summary>A hardware driver delivered through Windows Update, e.g. "NVIDIA - Display - 32.0.15.6094".</summary>
    DriverUpdate,

    /// <summary>A kernel or file system driver registered as a service. Many programs do this every time they start.</summary>
    DriverInstalled,

    /// <summary>An ordinary (user-mode) Windows service was registered.</summary>
    ServiceInstalled,

    /// <summary>A program installed through Windows Installer (MSI). Other installers don't log, so this isn't every program.</summary>
    ProgramInstalled,

    ProgramRemoved,
}

/// <summary>
/// A change to the system that Windows logged: an update, a driver, a service or a program. Changes explain
/// crashes that start "for no reason": the reason is often something that was installed shortly before.
/// </summary>
/// <param name="Name">What changed, e.g. "2026-11 Cumulative Update for Windows 11 (KB5070000)" or "IOMap".</param>
/// <param name="Version">A version or KB number when the log gives one.</param>
/// <param name="Minor">
/// Routine changes that rarely matter for stability and would drown out the rest: Defender definition updates
/// (several a day) and Microsoft Store app updates.
/// </param>
public sealed record SystemChange(ChangeType Type, string Name, string? Version, bool Minor)
{
    /// <summary>The version it replaced, when the log says so itself (Debian's does, Windows' doesn't).</summary>
    public string? PreviousVersion { get; init; }
}
