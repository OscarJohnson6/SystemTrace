using SystemTrace.Core.Models;

namespace SystemTrace.Core.Interfaces;

/// <summary>Reads diagnostically relevant records from the platform's system logs.</summary>
public interface IEventLogProvider
{
    /// <summary>
    /// Identifies which events are collected and how they're interpreted. When it changes, the history
    /// re-collects everything the logs still hold, so new event types and better parsing reach old history too.
    /// </summary>
    string CatalogVersion { get; }

    /// <param name="since">Only return events at or after this time; null for all available history.</param>
    Task<EventCollectionResult> CollectAsync(DateTimeOffset? since, CancellationToken cancellationToken = default);
}
