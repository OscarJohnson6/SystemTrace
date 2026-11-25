namespace SystemTrace.Core.Models;

public enum EventSourceStatus
{
    Read,
    NotFound,
    AccessDenied,
    Failed,
}

/// <summary>
/// The outcome of reading one log. Reported for every source, so a report can show what
/// was skipped and why, instead of implying that an unreadable log had no errors.
/// </summary>
public sealed record EventSourceResult(
    string Source,
    EventSourceStatus Status,
    int EventCount,
    string? Detail);

/// <param name="Since">The start of the collection window; null means all available history.</param>
public sealed record EventCollectionResult(
    DateTimeOffset? Since,
    IReadOnlyList<DiagnosticEvent> Events,
    IReadOnlyList<EventSourceResult> Sources);
