namespace SystemTrace.Core.Models;

public enum CrashKind
{
    /// <summary>The OS recorded a stop code: a confirmed kernel crash.</summary>
    KernelCrash,

    /// <summary>No stop code, and the power button was held: the system was forced off, usually because it hung.</summary>
    ForcedPowerOff,

    /// <summary>No stop code and no power-button press. Consistent with power loss, a hard hang, or a crash that could not be recorded.</summary>
    UnexplainedShutdown,
}

/// <summary>
/// One crash or unexpected shutdown, built from every log record it produced.
/// A single crash typically yields several records (Kernel-Power 41, EventLog 6008, a bugcheck
/// report, a dump status), and they must count as one incident, not several.
/// </summary>
/// <param name="DetectedAt">When the OS recorded the incident, normally during the next boot. The failure itself happened shortly before.</param>
/// <param name="Notes">Plain-language statements of what the evidence shows, and what it does not.</param>
public sealed record CrashIncident(
    CrashKind Kind,
    DateTimeOffset DetectedAt,
    BugCheck? BugCheck,
    string? DumpPath,
    IReadOnlyList<DiagnosticEvent> Evidence,
    IReadOnlyList<string> Notes);

/// <summary>Kernel crashes sharing a stop-code signature, such as every 0x1A/0x41792.</summary>
public sealed record CrashSignatureGroup(
    string Signature,
    string? Name,
    IReadOnlyList<CrashIncident> Incidents)
{
    public int Count => Incidents.Count;
    public DateTimeOffset FirstSeen => Incidents.Min(i => i.DetectedAt);
    public DateTimeOffset LastSeen => Incidents.Max(i => i.DetectedAt);
}

/// <summary>Repetitions of one kind of event about one subject, e.g. every failure of one service.</summary>
public sealed record EventGroup(
    EventKind Kind,
    string Provider,
    int EventId,
    string? Subject,
    int Count,
    DateTimeOffset FirstSeen,
    DateTimeOffset LastSeen);

public sealed record EventAnalysis(
    IReadOnlyList<CrashIncident> Crashes,
    IReadOnlyList<CrashSignatureGroup> CrashSignatures,
    IReadOnlyList<EventGroup> EventGroups)
{
    /// <summary>Hardware test results, newest first, whether they passed or not.</summary>
    public IReadOnlyList<DiagnosticEvent> HardwareTests { get; init; } = [];

    /// <summary>Every drive error, oldest first. Left out of exports: a failing drive logs thousands, and the groups count them.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<DiagnosticEvent> DriveErrors { get; init; } = [];
}
