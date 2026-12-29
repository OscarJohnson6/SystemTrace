using System.ComponentModel;
using System.Runtime.Versioning;

namespace SystemTrace.Linux.Events;

/// <summary>
/// Lets the system say when it logged something, so nothing has to be polled: "journalctl --follow" waits for journal
/// records of the kinds SystemTrace reads, and the kernel reports changes to Debian's package log. It only says that
/// something happened; reading it stays the job of <see cref="LinuxEventLogProvider"/>.
/// </summary>
[SupportedOSPlatform("linux")]
internal sealed class LinuxLogWatcher : IDisposable
{
    private readonly List<IDisposable> _watchers = [];

    /// <param name="onEvent">Called on a background thread.</param>
    public LinuxLogWatcher(Action onEvent)
    {
        // A log that's missing or can't be watched: a refresh reports that, and the other can still be watched.
        try
        {
            _watchers.Add(LinuxCommand.Follow(
                "journalctl", ["--follow", "--lines=0", "--quiet", "--output=cat", .. LinuxEventLogProvider.AnyOf(JournalCatalog.Matches)], onEvent));
        }
        catch (Win32Exception)
        {
        }

        try
        {
            var packages = new FileSystemWatcher("/var/log", "dpkg.log") { NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size };
            _watchers.Add(packages);
            packages.Changed += (_, _) => onEvent();
            packages.EnableRaisingEvents = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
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
