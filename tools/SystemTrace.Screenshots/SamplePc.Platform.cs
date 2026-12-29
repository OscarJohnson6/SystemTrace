using SystemTrace.Core.Interfaces;
using SystemTrace.Core.Models;

namespace SystemTrace.Screenshots;

// The made-up PC as a system the window can run on. What the pictures don't use fails loudly instead of reading this computer.
internal sealed partial class SamplePc : IPlatform, ISystemInfoProvider, IInventoryProvider, ICrashDumps
{
    public string Name => "Windows";

    public ISystemInfoProvider SystemInfo => this;

    public IConfigurationProvider Configuration => this;

    IEventLogProvider IPlatform.Events => this;

    public IInventoryProvider Inventory => this;

    public ICrashDumps CrashDumps => this;

    public IReadOnlyList<ChangeType> LoggedChanges { get; } = Enum.GetValues<ChangeType>();

    public string? LoggedChangesNote => "Programs installed without Windows Installer don't appear here; their drivers and services do.";

    public (string Folder, string ShortName) UserFolder => (Path.GetTempPath(), "%LOCALAPPDATA%");

    public string Folder => @"C:\Windows\Minidump";

    public string InstallDebuggerCommand => "winget";

    public async Task<SystemInfo> GetSystemInfoAsync(CancellationToken cancellationToken = default) =>
        (await GetSnapshotAsync(cancellationToken)).System;

    public IMetricSource? CreateMetricSource() => null;

    public IProcessSource? CreateProcessSource() => null;

    public IDisposable? WatchEvents(Action onEvent) => null;

    public string? StorageRedirectionNotice(string databasePath) => null;

    public void StopTaskbarFlash(nint window)
    {
    }

    public bool MarksMicrosoftParts => true;

    public InventorySnapshot Collect(string? systemVersion, IProgress<InventoryProgress>? progress, CancellationToken cancellationToken) =>
        NotInPictures<InventorySnapshot>();

    public IReadOnlyList<DumpFile>? List() => null;

    public IReadOnlyList<string>? NotYetCopied(string destination) => null;

    public Task<string?> CopyAsync(string destination, CancellationToken cancellationToken) => NotInPictures<Task<string?>>();

    public bool TryRunCopyHelper(string[] args, out int exitCode)
    {
        exitCode = 0;
        return false;
    }

    public DebuggerAvailability FindDebugger(string debuggerFolder) => new(null, null, null, 0);

    public DebuggerLocation CopyDebuggerEngine(string packageFolder, string version, string debuggerFolder) => NotInPictures<DebuggerLocation>();

    public Task<DebuggerInstallOutcome> InstallDebuggerAsync(string debuggerFolder, CancellationToken cancellationToken) =>
        NotInPictures<Task<DebuggerInstallOutcome>>();

    public Task<string> AnalyzeAsync(
        DebuggerLocation debugger, string dumpPath, string symbolCache, bool useSymbolServer, TimeSpan timeout, CancellationToken cancellationToken) =>
        NotInPictures<Task<string>>();

    private static T NotInPictures<T>() => throw new NotSupportedException("The pictures' made-up PC doesn't have this.");
}
