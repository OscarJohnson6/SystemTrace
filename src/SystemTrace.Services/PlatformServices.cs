using SystemTrace.Core.Interfaces;
using SystemTrace.Linux;
using SystemTrace.Windows;
using SystemTrace.Windows.Configuration;
using SystemTrace.Windows.Events;
using SystemTrace.Windows.Metrics;

namespace SystemTrace.Services;

/// <summary>
/// The one place that chooses a platform implementation. Everything else depends only
/// on the Core interfaces. The OperatingSystem.Is* guards also satisfy the CA1416 analyzer.
/// </summary>
public static class PlatformServices
{
    public static ISystemInfoProvider CreateSystemInfoProvider()
    {
        if (OperatingSystem.IsWindows())
        {
            return new WindowsSystemInfoProvider();
        }

        if (OperatingSystem.IsLinux())
        {
            return new LinuxSystemInfoProvider();
        }

        throw Unsupported();
    }

    public static IConfigurationProvider CreateConfigurationProvider()
    {
        if (OperatingSystem.IsWindows())
        {
            return new WindowsConfigurationProvider();
        }

        if (OperatingSystem.IsLinux())
        {
            return new LinuxConfigurationProvider();
        }

        throw Unsupported();
    }

    /// <returns>Null where live recording is not implemented yet (Linux: /proc and /sys support is planned).</returns>
    public static IMetricSource? CreateMetricSource() =>
        OperatingSystem.IsWindows() ? new WindowsMetricSource() : null;

    /// <returns>Null where event collection is not implemented yet (Linux: journal support is planned).</returns>
    public static IEventLogProvider? CreateEventLogProvider() =>
        OperatingSystem.IsWindows() ? new WindowsEventLogProvider() : null;

    private static PlatformNotSupportedException Unsupported() =>
        new("SystemTrace currently supports Windows and Linux.");
}
