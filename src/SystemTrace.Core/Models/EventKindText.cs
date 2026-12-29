namespace SystemTrace.Core.Models;

/// <summary>Display names for event kinds, shared by every front end so the wording matches.</summary>
public static class EventKindText
{
    public static string Describe(EventKind kind) => kind switch
    {
        EventKind.HardwareError => "Hardware error",
        EventKind.DisplayDriverRecovery => "Display driver reset",
        EventKind.ApplicationCrash => "Application crash",
        EventKind.ServiceFailure => "Service failure",
        EventKind.UpdateFailure => "Update failure",
        EventKind.TracingSessionFailure => "Tracing failure",
        EventKind.UnexpectedShutdown => "Unexpected shutdown",
        EventKind.DirtyShutdown => "Dirty shutdown",
        EventKind.BugCheckReport => "Bugcheck report",
        EventKind.RequestedShutdown => "Requested shutdown",
        EventKind.CrashDumpStatus => "Crash dump status",
        EventKind.HardwareTest => "Hardware test",
        EventKind.SystemChange => "System change",
        EventKind.OutOfMemory => "Out of memory",
        EventKind.DiskError => "Drive error",
        EventKind.LowPower => "Low power",
        _ => kind.ToString(),
    };
}
