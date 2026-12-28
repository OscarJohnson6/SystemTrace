using SystemTrace.Core.Models;

namespace SystemTrace.Core.Reporting;

/// <summary>
/// A self-contained export of everything one run found, meant to be read by a person, a script,
/// or a language model without access to SystemTrace. It therefore carries its own definitions
/// and states which logs could not be read.
/// </summary>
/// <param name="SchemaVersion">Incremented when the shape changes incompatibly.</param>
/// <param name="Redacted">True if personal details were replaced before writing; see <see cref="ReportRedactor"/>.</param>
/// <param name="Definitions">Plain-language meaning of the terms used in this report.</param>
public sealed record DiagnosticReport(
    int SchemaVersion,
    ReportTool Tool,
    DateTimeOffset GeneratedAt,
    ReportWindow Window,
    bool Redacted,
    IReadOnlyDictionary<string, string> Definitions,
    ConfigurationSnapshot Configuration,
    IReadOnlyList<EventSourceResult> EventSources,
    IReadOnlyList<ReportCrash> Crashes,
    IReadOnlyList<ReportSignature> CrashSignatures,
    IReadOnlyList<EventGroup> RecurringEvents,
    IReadOnlyList<Finding> Findings,
    IReadOnlyList<UserNote> UserNotes)
{
    /// <summary>What each crash dump in the window says (its header) and what the Windows debugger made of it, when analyzed.</summary>
    public IReadOnlyList<DumpAnalysis> CrashDumps { get; init; } = [];

    /// <summary>The periods each log was collected for; see the definition.</summary>
    public IReadOnlyList<LogCoverage> LogCoverage { get; init; } = [];

    /// <summary>The drivers loaded in every one of <see cref="CrashDumps"/>, so each dump lists only its others.</summary>
    public IReadOnlyList<string> DriversInEveryDump { get; init; } = [];

    /// <summary>Updates, drivers, services and programs installed or removed in the window, grouped; without the routine ones.</summary>
    public IReadOnlyList<ReportChange> Changes { get; init; } = [];

    public ReportRoutineChanges? RoutineChanges { get; init; }
}

public sealed record ReportTool(string Name, string Version);

/// <param name="Since">Start of the event window; null means all available history.</param>
public sealed record ReportWindow(DateTimeOffset? Since, DateTimeOffset Until);

/// <param name="Id">Stable within this report ("CRASH-001" is the oldest), so signatures can refer to crashes.</param>
public sealed record ReportCrash(
    string Id,
    CrashKind Kind,
    DateTimeOffset DetectedAt,
    BugCheck? BugCheck,
    string? DumpPath,
    IReadOnlyList<string> Notes,
    IReadOnlyList<ReportEvidence> Evidence);

public sealed record ReportSignature(
    string Signature,
    string? Name,
    int Count,
    DateTimeOffset FirstSeen,
    DateTimeOffset LastSeen,
    IReadOnlyList<string> CrashIds);

/// <summary>An original log record, as recorded, so any finding can be checked against the source log.</summary>
public sealed record ReportEvidence(
    string Provider,
    string Channel,
    int EventId,
    long? RecordId,
    DateTimeOffset Timestamp,
    EventSeverity Severity,
    EventKind Kind,
    string? Message,
    IReadOnlyDictionary<string, string> Data);
