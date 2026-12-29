using SystemTrace.Core.Interfaces;
using SystemTrace.Core.Models;
using SystemTrace.Linux;
using SystemTrace.Linux.Events;
using SystemTrace.Windows;
using SystemTrace.Windows.Configuration;
using SystemTrace.Windows.Events;
using SystemTrace.Windows.Interop;
using SystemTrace.Windows.Metrics;

namespace SystemTrace.Services;

/// <summary>A made-up PC, for the README's pictures.</summary>
internal sealed record SampleSources(IEventLogProvider Events, IConfigurationProvider Configuration);

/// <summary>
/// The one place that chooses a platform implementation. Everything else depends only
/// on the Core interfaces. The OperatingSystem.Is* guards also satisfy the CA1416 analyzer.
/// </summary>
public static class PlatformServices
{
    /// <summary>Set only by tools/SystemTrace.Screenshots, so a picture can't show anything from the computer it's made on.</summary>
    internal static SampleSources? Sample { get; set; }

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
        if (Sample is not null)
        {
            return Sample.Configuration;
        }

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

    /// <returns>Null where live recording isn't supported.</returns>
    public static IMetricSource? CreateMetricSource() =>
        OperatingSystem.IsWindows() ? new WindowsMetricSource()
        : OperatingSystem.IsLinux() ? new LinuxMetricSource()
        : null;

    /// <returns>Null where per-program usage isn't implemented yet.</returns>
    public static IProcessSource? CreateProcessSource() =>
        OperatingSystem.IsWindows() ? new WindowsProcessSource()
        : OperatingSystem.IsLinux() ? new LinuxProcessSource()
        : null;

    /// <returns>Null where event collection is not implemented yet.</returns>
    public static IEventLogProvider? CreateEventLogProvider() =>
        Sample is not null ? Sample.Events
        : OperatingSystem.IsWindows() ? new WindowsEventLogProvider()
        : OperatingSystem.IsLinux() ? new LinuxEventLogProvider()
        : null;

    public static bool CanWatchEvents => OperatingSystem.IsWindows();

    /// <summary>Calls back, on a background thread, when the system logs an event SystemTrace collects, until disposed.</summary>
    /// <returns>Null where <see cref="CanWatchEvents"/> is false.</returns>
    public static IDisposable? WatchEvents(Action onEvent) =>
        OperatingSystem.IsWindows() ? new WindowsEventLogWatcher(onEvent) : null;

    /// <summary>Clears the attention highlight a window can get in the taskbar just for opening.</summary>
    public static void StopTaskbarFlash(nint window)
    {
        if (OperatingSystem.IsWindows())
        {
            TaskbarButton.StopFlashing(window);
        }
    }

    /// <returns>Kernel crash dump files on disk; null where they can't be listed (or on Linux, for now).</returns>
    public static IReadOnlyList<DumpFile>? ListCrashDumps() =>
        Sample is null && OperatingSystem.IsWindows() ? CrashDumpFiles.List() : null;

    /// <summary>
    /// A warning when this process's AppData writes are redirected (it runs inside a packaged Windows app), so a
    /// history at <paramref name="databasePath"/> is a private copy that other programs can't see. Null otherwise.
    /// </summary>
    public static string? StorageRedirectionNotice(string databasePath)
    {
        if (Sample is not null
            || !OperatingSystem.IsWindows()
            || Path.GetDirectoryName(Path.GetFullPath(databasePath)) is not { } folder
            || AppDataRedirection.FindRedirectedFolder(folder) is not { } actualFolder)
        {
            return null;
        }

        var actual = Path.Combine(actualFolder, Path.GetFileName(databasePath));
        return $"Windows redirects this program's AppData (it was started from inside a packaged app), so this history is "
            + $"really stored at {actual}, a private copy other programs don't see. Run SystemTrace from an ordinary terminal to use the shared history.";
    }

    private static PlatformNotSupportedException Unsupported() =>
        new("SystemTrace currently supports Windows and Linux.");
}
