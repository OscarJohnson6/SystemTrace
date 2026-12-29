using System.Runtime.Versioning;
using SystemTrace.Core.Interfaces;
using SystemTrace.Core.Models;
using SystemTrace.Windows.Configuration;
using SystemTrace.Windows.Dumps;
using SystemTrace.Windows.Events;
using SystemTrace.Windows.Interop;
using SystemTrace.Windows.Inventory;
using SystemTrace.Windows.Metrics;

namespace SystemTrace.Windows;

/// <summary>What SystemTrace can do on Windows.</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsPlatform : IPlatform
{
    public string Name => "Windows";

    public ISystemInfoProvider SystemInfo { get; } = new WindowsSystemInfoProvider();

    public IConfigurationProvider Configuration { get; } = new WindowsConfigurationProvider();

    public IEventLogProvider Events { get; } = new WindowsEventLogProvider();

    public IInventoryProvider Inventory { get; } = new WindowsInventoryProvider();

    public ICrashDumps CrashDumps { get; } = new WindowsCrashDumps();

    public IReadOnlyList<ChangeType> LoggedChanges { get; } = Enum.GetValues<ChangeType>();

    public string LoggedChangesNote => "Programs installed without Windows Installer don't appear here; their drivers and services do.";

    // File Explorer also opens a path that starts like this.
    public (string Folder, string ShortName) UserFolder =>
        (Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "%LOCALAPPDATA%");

    public IMetricSource CreateMetricSource() => new WindowsMetricSource();

    public IProcessSource CreateProcessSource() => new WindowsProcessSource();

    public IDisposable WatchEvents(Action onEvent) => new WindowsEventLogWatcher(onEvent);

    public void StopTaskbarFlash(nint window) => TaskbarButton.StopFlashing(window);

    /// <summary>
    /// This process's AppData writes are redirected when it runs inside a packaged Windows app, so a history there is a
    /// private copy that other programs can't see.
    /// </summary>
    public string? StorageRedirectionNotice(string databasePath)
    {
        if (Path.GetDirectoryName(Path.GetFullPath(databasePath)) is not { } folder
            || AppDataRedirection.FindRedirectedFolder(folder) is not { } actualFolder)
        {
            return null;
        }

        var actual = Path.Combine(actualFolder, Path.GetFileName(databasePath));
        return $"Windows redirects this program's AppData (it was started from inside a packaged app), so this history is "
            + $"really stored at {actual}, a private copy other programs don't see. Run SystemTrace from an ordinary terminal to use the shared history.";
    }
}
