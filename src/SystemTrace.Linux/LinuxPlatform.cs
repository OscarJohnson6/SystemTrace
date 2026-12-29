using System.Runtime.Versioning;
using SystemTrace.Core.Interfaces;
using SystemTrace.Core.Models;
using SystemTrace.Linux.Events;
using SystemTrace.Linux.Inventory;

namespace SystemTrace.Linux;

/// <summary>What SystemTrace can do on Linux.</summary>
[SupportedOSPlatform("linux")]
public sealed class LinuxPlatform : IPlatform
{
    public string Name => "Linux";

    public ISystemInfoProvider SystemInfo { get; } = new LinuxSystemInfoProvider();

    public IConfigurationProvider Configuration { get; } = new LinuxConfigurationProvider();

    public IEventLogProvider Events { get; } = new LinuxEventLogProvider();

    public IInventoryProvider Inventory { get; } = new LinuxInventoryProvider();

    public ICrashDumps? CrashDumps => null;

    public IReadOnlyList<ChangeType> LoggedChanges { get; } = [ChangeType.DriverUpdate, ChangeType.ProgramInstalled, ChangeType.ProgramRemoved];

    public string? LoggedChangesNote => null;

    public (string Folder, string ShortName) UserFolder =>
        (Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "~");

    public IMetricSource CreateMetricSource() => new LinuxMetricSource();

    public IProcessSource CreateProcessSource() => new LinuxProcessSource();

    public IDisposable WatchEvents(Action onEvent) => new LinuxLogWatcher(onEvent);

    public string? StorageRedirectionNotice(string databasePath) => null;

    public void StopTaskbarFlash(nint window)
    {
    }
}
