using System.Diagnostics.Eventing.Reader;
using System.Runtime.Versioning;
using SystemTrace.Core.Interfaces;
using SystemTrace.Core.Models;

namespace SystemTrace.Windows.Events;

/// <summary>
/// Reads the cataloged events from the Windows Event Log. Each channel is queried once with an
/// XPath filter on event ID and time, so Windows does the filtering instead of SystemTrace
/// reading every record. Provider matching then happens in <see cref="WindowsEventCatalog"/>.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsEventLogProvider : IEventLogProvider
{
    public string CatalogVersion => WindowsEventCatalog.Version;

    public Task<EventCollectionResult> CollectAsync(DateTimeOffset? since, CancellationToken cancellationToken = default) =>
        // EventLogReader is synchronous; keep it off the caller's thread (the GUI's, later).
        Task.Run(() => Collect(since, cancellationToken), cancellationToken);

    private static EventCollectionResult Collect(DateTimeOffset? since, CancellationToken cancellationToken)
    {
        var events = new List<DiagnosticEvent>();
        var sources = new List<EventSourceResult>();

        foreach (var channel in WindowsEventCatalog.Channels)
        {
            var before = events.Count;
            try
            {
                var oldest = OldestRecord(channel);
                ReadChannel(channel, since, events, cancellationToken);
                sources.Add(new EventSourceResult(channel, EventSourceStatus.Read, events.Count - before, null) { OldestRecord = oldest });
            }
            catch (EventLogNotFoundException)
            {
                sources.Add(new EventSourceResult(channel, EventSourceStatus.NotFound, 0, "This log does not exist on this system."));
            }
            catch (UnauthorizedAccessException)
            {
                sources.Add(new EventSourceResult(channel, EventSourceStatus.AccessDenied, 0, "Reading this log requires administrator rights."));
            }
            catch (EventLogException ex)
            {
                sources.Add(new EventSourceResult(channel, EventSourceStatus.Failed, events.Count - before, ex.Message));
            }
        }

        return new EventCollectionResult(since, events, sources);
    }

    // Without a filter, the reader starts at the oldest record, so this reads one record however large the log is.
    private static DateTimeOffset? OldestRecord(string channel)
    {
        using var reader = new EventLogReader(new EventLogQuery(channel, PathType.LogName));
        using var record = reader.ReadEvent();
        return record?.TimeCreated is { } created ? new DateTimeOffset(created) : null;
    }

    private static void ReadChannel(string channel, DateTimeOffset? since, List<DiagnosticEvent> events, CancellationToken cancellationToken)
    {
        var query = new EventLogQuery(channel, PathType.LogName, WindowsEventCatalog.BuildXPath(channel, since));
        using var reader = new EventLogReader(query);

        while (reader.ReadEvent() is { } record)
        {
            using (record)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (WindowsEventInterpreter.Interpret(ToRaw(record, channel)) is { } diagnosticEvent)
                {
                    events.Add(diagnosticEvent);
                }
            }
        }
    }

    private static RawWindowsEvent ToRaw(EventRecord record, string channel) => new(
        record.ProviderName ?? string.Empty,
        channel,
        record.Id,
        record.TimeCreated is { } created ? new DateTimeOffset(created) : DateTimeOffset.MinValue,
        record.Level,
        record.RecordId,
        EventXml.ParseData(record.ToXml()),
        TryFormatMessage(record));

    // Rendering needs the provider's message resources, which may be missing (uninstalled
    // software, a different language pack). The structured data is still usable without it.
    private static string? TryFormatMessage(EventRecord record)
    {
        try
        {
            return record.FormatDescription()?.Trim();
        }
        catch (EventLogException)
        {
            return null;
        }
    }
}
