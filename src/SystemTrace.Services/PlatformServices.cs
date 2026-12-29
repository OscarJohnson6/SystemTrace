using SystemTrace.Core.Interfaces;
using SystemTrace.Linux;
using SystemTrace.Windows;

namespace SystemTrace.Services;

/// <summary>The one place that asks which system this is. Everything else uses what <see cref="Current"/> offers.</summary>
public static class PlatformServices
{
    private static readonly Lazy<IPlatform> Detected = new(Detect);

    public static IPlatform Current => Replacement ?? Detected.Value;

    /// <summary>
    /// A made-up system. Set only by tests and by tools/SystemTrace.Screenshots, so a picture can't show anything from the
    /// computer it's made on.
    /// </summary>
    internal static IPlatform? Replacement { get; set; }

    // The guards also satisfy the analyzer that stops Windows-only code from being called elsewhere (CA1416).
    private static IPlatform Detect() =>
        OperatingSystem.IsWindows() ? new WindowsPlatform()
        : OperatingSystem.IsLinux() ? new LinuxPlatform()
        : throw new PlatformNotSupportedException("SystemTrace supports Windows and Linux.");
}
