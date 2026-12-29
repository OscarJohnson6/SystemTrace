using System.Diagnostics.Eventing.Reader;
using System.Runtime.Versioning;

namespace SystemTrace.Windows.Events;

/// <summary>
/// Asks Windows to report new cataloged events, so nothing has to be polled: it costs nothing until one is logged.
/// It only says that something happened; reading it stays the job of <see cref="WindowsEventLogProvider"/>.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsEventLogWatcher : IDisposable
{
    private readonly List<EventLogWatcher> _watchers = [];

    /// <param name="onEvent">Called on a background thread.</param>
    public WindowsEventLogWatcher(Action onEvent)
    {
        foreach (var channel in WindowsEventCatalog.Channels)
        {
            var watcher = new EventLogWatcher(new EventLogQuery(channel, PathType.LogName, WindowsEventCatalog.BuildXPath(channel, null)));
            watcher.EventRecordWritten += (_, e) =>
            {
                e.EventRecord?.Dispose();
                onEvent();
            };
            try
            {
                watcher.Enabled = true;
                _watchers.Add(watcher);
            }
            catch (Exception ex) when (ex is EventLogException or UnauthorizedAccessException)
            {
                // A log that's missing or not readable: a refresh reports that, and the others can still be watched.
                watcher.Dispose();
            }
        }
    }

    public void Dispose()
    {
        foreach (var watcher in _watchers)
        {
            watcher.Dispose();
        }
    }
}
