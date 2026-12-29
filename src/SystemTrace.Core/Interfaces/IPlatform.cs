using SystemTrace.Core.Models;

namespace SystemTrace.Core.Interfaces;

/// <summary>
/// Everything one operating system can offer SystemTrace: one class per system, in that system's own project. A part a
/// system doesn't have (yet) is null; the window then hides it and the command line says so. Nothing else asks which
/// system it's running on.
/// </summary>
public interface IPlatform
{
    /// <summary>"Windows" or "Linux", for messages.</summary>
    string Name { get; }

    ISystemInfoProvider SystemInfo { get; }

    IConfigurationProvider Configuration { get; }

    IEventLogProvider? Events { get; }

    /// <summary>What a deep scan saves; null where there is no deep scan.</summary>
    IInventoryProvider? Inventory { get; }

    /// <summary>Crash dump files and the debugger that reads them.</summary>
    ICrashDumps? CrashDumps { get; }

    /// <summary>The kinds of installs and updates this system's logs can show.</summary>
    IReadOnlyList<ChangeType> LoggedChanges { get; }

    /// <summary>What those logs leave out, in one sentence; null if nothing worth saying.</summary>
    string? LoggedChangesNote { get; }

    /// <summary>The user's own folder and its short name, so the account name can be left out of paths on screen.</summary>
    (string Folder, string ShortName) UserFolder { get; }

    /// <summary>A new one per recording, as it compares each reading with the one before. Null where recording isn't possible.</summary>
    IMetricSource? CreateMetricSource();

    /// <summary>Like <see cref="CreateMetricSource"/>, for each running program.</summary>
    IProcessSource? CreateProcessSource();

    /// <summary>Calls back, on a background thread, when the system logs an event SystemTrace collects, until disposed.</summary>
    /// <returns>Null where the logs can't be watched; then they're only read on request.</returns>
    IDisposable? WatchEvents(Action onEvent);

    /// <summary>A warning when the history at <paramref name="databasePath"/> isn't really stored there; null when all is well.</summary>
    string? StorageRedirectionNotice(string databasePath);

    /// <summary>Clears the attention highlight a window can get in the taskbar just for opening.</summary>
    void StopTaskbarFlash(nint window);
}
