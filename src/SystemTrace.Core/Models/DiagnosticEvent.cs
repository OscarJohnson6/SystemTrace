namespace SystemTrace.Core.Models;

public enum EventSeverity
{
    Unknown,
    Verbose,
    Information,
    Warning,
    Error,
    Critical,
}

/// <summary>
/// What a recognized event means, independent of how the platform identifies it.
/// The platform layer maps (provider, channel, event ID) to a kind; event IDs alone are
/// never enough, because unrelated providers reuse the same numbers.
/// </summary>
public enum EventKind
{
    /// <summary>The system restarted without shutting down cleanly (Windows: Kernel-Power 41).</summary>
    UnexpectedShutdown,

    /// <summary>The event log noticed the previous shutdown was unexpected (Windows: EventLog 6008).</summary>
    DirtyShutdown,

    /// <summary>A kernel crash was reported after restarting, with its stop code (Windows: WER-SystemErrorReporting 1001).</summary>
    BugCheckReport,

    /// <summary>A process or user asked for a shutdown or restart (Windows: User32 1074).</summary>
    RequestedShutdown,

    /// <summary>The OS reported whether a crash dump was written (Windows: volmgr 161/162).</summary>
    CrashDumpStatus,

    /// <summary>Firmware or hardware reported an error (Windows: WHEA-Logger 17/18/19).</summary>
    HardwareError,

    /// <summary>The display driver stopped responding and was reset (Windows: Display 4101).</summary>
    DisplayDriverRecovery,

    ApplicationCrash,
    UpdateFailure,
    TracingSessionFailure,
    ServiceFailure,

    /// <summary>A hardware test finished or was stopped (Windows: MemoryDiagnostics-Results 1101/1102/1103).</summary>
    HardwareTest,

    /// <summary>An update, driver, service or program was installed or removed; see <see cref="DiagnosticEvent.Change"/>.</summary>
    SystemChange,

    /// <summary>Memory ran out and the kernel ended a program to free some. Linux only.</summary>
    OutOfMemory,

    /// <summary>A drive couldn't read or write, or its file system is damaged. Linux only so far.</summary>
    DiskError,

    /// <summary>The power supply's voltage dropped too low (Raspberry Pi).</summary>
    LowPower,
}

/// <summary>What a <see cref="EventKind.DiskError"/> says beyond "an error", kept in the event's detail.</summary>
public static class DriveErrorDetail
{
    public const string NotResponding = "stopped responding";

    /// <summary>The system stopped all saving to the drive's file system, to prevent more damage.</summary>
    public const string ReadOnly = "switched to read-only";
}

public enum TestOutcome
{
    Passed,
    Failed,

    /// <summary>Stopped before finishing. Errors found before stopping still count.</summary>
    Aborted,
}

/// <summary>
/// The result of a hardware test. A failed test is the strongest evidence SystemTrace collects: it is the
/// hardware reporting its own fault under controlled conditions, not a pattern inferred from crashes.
/// </summary>
/// <param name="Errors">Errors the test reported (bad memory pages), or null if it doesn't report a count.</param>
/// <param name="Summary">The test's own figures in words, e.g. "12 passes over 63.9 GiB, 1 bad page".</param>
public sealed record HardwareTestResult(string TestName, TestOutcome Outcome, int? Errors, string Summary)
{
    /// <summary>Errors were found, whether or not the test ran to completion.</summary>
    public bool FoundErrors => Outcome == TestOutcome.Failed || Errors > 0;
}

/// <summary>A normalized OS log record that SystemTrace recognized as diagnostically relevant.</summary>
public sealed record DiagnosticEvent(
    string Provider,
    string Channel,
    int EventId, // 0 on Linux, whose logs have no event numbers.
    DateTimeOffset Timestamp,
    EventSeverity Severity,
    EventKind Kind)
{
    private static readonly IReadOnlyDictionary<string, string> EmptyData = new Dictionary<string, string>();

    /// <summary>The platform's own record identifier, so evidence can be traced back to the original log.</summary>
    public long? RecordId { get; init; }

    /// <summary>What the event is about: an application, service, tracing session, update or driver name.</summary>
    public string? Subject { get; init; }

    /// <summary>A short platform-provided qualifier, e.g. "restart: Other (Unplanned)" for a requested shutdown.</summary>
    public string? Detail { get; init; }

    /// <summary>The stop code, when the event reports a kernel crash.</summary>
    public BugCheck? BugCheck { get; init; }

    /// <summary>A file the event refers to, such as a crash dump.</summary>
    public string? FilePath { get; init; }

    /// <summary>The outcome, when the event reports a hardware test.</summary>
    public HardwareTestResult? Test { get; init; }

    /// <summary>What changed, when the event reports an installed update, driver, service or program.</summary>
    public SystemChange? Change { get; init; }

    /// <summary>The power button was held to force the shutdown (Windows: Kernel-Power 41 PowerButtonTimestamp).</summary>
    public bool PowerButtonPressed { get; init; }

    /// <summary>The OS's own rendered message, kept as original evidence. Null if it could not be rendered.</summary>
    public string? Message { get; init; }

    /// <summary>The raw event fields as the OS recorded them.</summary>
    public IReadOnlyDictionary<string, string> Data { get; init; } = EmptyData;
}
