using SystemTrace.Core.Models;

namespace SystemTrace.Core.Interfaces;

/// <summary>Reads diagnostically relevant records from the platform's system logs.</summary>
public interface IEventLogProvider
{
    /// <param name="since">Only return events at or after this time; null for all available history.</param>
    Task<EventCollectionResult> CollectAsync(DateTimeOffset? since, CancellationToken cancellationToken = default);
}
