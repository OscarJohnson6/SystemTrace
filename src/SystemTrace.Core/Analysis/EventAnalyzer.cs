using SystemTrace.Core.Models;

namespace SystemTrace.Core.Analysis;

/// <summary>
/// Turns a flat list of events into crash incidents, recurring crash signatures and
/// recurring event groups. Deterministic and side-effect free, so it can be tested with
/// synthetic events instead of real crashes.
/// </summary>
public static class EventAnalyzer
{
    /// <summary>
    /// Events this close together around a restart belong to the same incident. Restart
    /// records (Kernel-Power 41, EventLog 6008) appear within seconds of boot, but the bugcheck
    /// report is written later, once Windows Error Reporting runs after logon.
    /// </summary>
    public static readonly TimeSpan IncidentWindow = TimeSpan.FromMinutes(10);

    private static readonly HashSet<EventKind> AnchorKinds =
        [EventKind.UnexpectedShutdown, EventKind.DirtyShutdown, EventKind.BugCheckReport];

    // Evidence that is attached to a nearby crash rather than starting an incident of its own.
    private static readonly HashSet<EventKind> SupportingKinds =
        [EventKind.CrashDumpStatus, EventKind.HardwareError, EventKind.DisplayDriverRecovery, EventKind.RequestedShutdown,
         EventKind.OutOfMemory, EventKind.DiskError, EventKind.LowPower];

    // Kinds summarized as recurring groups. Restart records are excluded: crashes already cover them.
    private static readonly HashSet<EventKind> GroupedKinds =
    [
        EventKind.HardwareError,
        EventKind.DisplayDriverRecovery,
        EventKind.ApplicationCrash,
        EventKind.UpdateFailure,
        EventKind.TracingSessionFailure,
        EventKind.ServiceFailure,
        EventKind.OutOfMemory,
        EventKind.DiskError,
        EventKind.LowPower,
    ];

    /// <summary>Event kinds reported as recurring groups (as opposed to crash incidents).</summary>
    public static IReadOnlySet<EventKind> RecurringKinds => GroupedKinds;

    public static EventAnalysis Analyze(IEnumerable<DiagnosticEvent> events)
    {
        var ordered = events.OrderBy(e => e.Timestamp).ToList();
        var crashes = BuildCrashIncidents(ordered);

        return new EventAnalysis(crashes, GroupBySignature(crashes), GroupEvents(ordered))
        {
            DriveErrors = ordered.Where(e => e.Kind == EventKind.DiskError).ToList(),
            HardwareTests = ordered.Where(e => e.Test is not null).OrderByDescending(e => e.Timestamp).ToList(),
        };
    }

    private static List<CrashIncident> BuildCrashIncidents(List<DiagnosticEvent> ordered)
    {
        var clusters = ClusterAnchors(ordered.Where(e => AnchorKinds.Contains(e.Kind)));

        // Attach each supporting event to the nearest incident within the window. Nearest, not
        // first: crashes minutes apart have overlapping windows, and each boot's dump-status
        // record belongs to that boot's incident.
        var attached = clusters.Select(_ => new List<DiagnosticEvent>()).ToList();
        foreach (var e in ordered.Where(e => SupportingKinds.Contains(e.Kind)))
        {
            var candidates = clusters
                .Select((anchors, index) => (Index: index, Distance: DistanceTo(anchors, e.Timestamp)))
                .Where(c => c.Distance <= IncidentWindow)
                .ToList();

            if (candidates.Count > 0)
            {
                attached[candidates.MinBy(c => c.Distance).Index].Add(e);
            }
        }

        return clusters
            .Select((anchors, index) => CreateIncident(anchors, anchors.Concat(attached[index]).OrderBy(e => e.Timestamp).ToList()))
            .ToList();
    }

    private static TimeSpan DistanceTo(List<DiagnosticEvent> anchors, DateTimeOffset time) =>
        time < anchors[0].Timestamp ? anchors[0].Timestamp - time
        : time > anchors[^1].Timestamp ? time - anchors[^1].Timestamp
        : TimeSpan.Zero;

    // Consecutive restart records form one incident, unless they are too far apart or a record
    // of the same kind repeats (two Kernel-Power 41s mean two restarts, however close together).
    private static List<List<DiagnosticEvent>> ClusterAnchors(IEnumerable<DiagnosticEvent> anchors)
    {
        var clusters = new List<List<DiagnosticEvent>>();
        foreach (var anchor in anchors)
        {
            var current = clusters.Count > 0 ? clusters[^1] : null;
            var belongs = current is not null
                && anchor.Timestamp - current[^1].Timestamp <= IncidentWindow
                && current.All(e => e.Kind != anchor.Kind);

            if (belongs)
            {
                current!.Add(anchor);
            }
            else
            {
                clusters.Add([anchor]);
            }
        }

        return clusters;
    }

    private static CrashIncident CreateIncident(List<DiagnosticEvent> anchors, List<DiagnosticEvent> evidence)
    {
        // The bugcheck report carries the authoritative stop code; Kernel-Power 41 repeats it.
        var bugCheck = anchors.FirstOrDefault(e => e.Kind == EventKind.BugCheckReport && e.BugCheck is not null)?.BugCheck
            ?? anchors.FirstOrDefault(e => e.BugCheck is not null)?.BugCheck;
        var dumpPath = anchors.FirstOrDefault(e => e.FilePath is not null)?.FilePath;
        var powerButton = anchors.Any(e => e.PowerButtonPressed);

        var kind = bugCheck is not null ? CrashKind.KernelCrash
            : powerButton ? CrashKind.ForcedPowerOff
            : CrashKind.UnexplainedShutdown;

        // volmgr 161 means the dump write failed, even though the bugcheck report still names the intended file.
        var dumpFailed = evidence.Any(e => e is { Kind: EventKind.CrashDumpStatus, EventId: 161 });

        // Notes state facts specific to this incident. What each CrashKind means in general is
        // defined once (ReportBuilder.Definitions), not repeated on every incident.
        var notes = new List<string>();
        switch (kind)
        {
            case CrashKind.KernelCrash when dumpFailed:
                notes.Add(dumpPath is null
                    ? "Windows recorded a stop code, but reported that the crash dump could not be written."
                    : $"Windows recorded a stop code and named {dumpPath}, but reported that writing the dump failed, so the file may be missing or incomplete.");
                break;
            case CrashKind.KernelCrash:
                notes.Add(dumpPath is null
                    ? "Windows recorded a stop code but no dump file path."
                    : $"Windows reported a crash dump at {dumpPath}.");
                break;
        }

        // A shutdown request logged before the restart means the system was asked to shut down
        // or restart, and then did not finish doing so cleanly.
        var restartedAt = anchors.FirstOrDefault(e => e.Kind == EventKind.UnexpectedShutdown)?.Timestamp ?? anchors[0].Timestamp;
        if (evidence.LastOrDefault(e => e.Kind == EventKind.RequestedShutdown && e.Timestamp <= restartedAt) is { } request)
        {
            var process = request.Subject?.Split('\\', '/')[^1] ?? "an unknown process";
            // The detail is Windows' own wording (e.g. "No title for this reason could be found"), so quote it rather than build a sentence from it.
            var detail = request.Detail is null ? string.Empty : $" ({request.Detail})";
            var minutes = Math.Max(0, (int)Math.Round((restartedAt - request.Timestamp).TotalMinutes));
            notes.Add($"{process} requested a shutdown or restart{detail} {minutes} minute(s) before the system came back up, but it did not shut down cleanly.");
        }

        if (dumpFailed && kind != CrashKind.KernelCrash)
        {
            notes.Add("Windows reported that a crash dump could not be written, which suggests a crash occurred that left no stop code.");
        }

        var hardwareErrors = evidence.Where(e => e.Kind == EventKind.HardwareError).ToList();
        if (hardwareErrors.Count > 0)
        {
            var devices = hardwareErrors.Select(e => e.Subject).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
            var from = devices.Count == 0 ? string.Empty : $" from {string.Join(", ", devices)}";
            notes.Add($"{hardwareErrors.Count} hardware error report(s){from} were logged within {IncidentWindow.TotalMinutes:0} minutes of this incident.");
        }

        if (evidence.Any(e => e.Kind == EventKind.DisplayDriverRecovery))
        {
            notes.Add("The display driver stopped responding and was reset near this incident.");
        }

        if (evidence.Any(e => e.Kind == EventKind.LowPower))
        {
            notes.Add("The power supply's voltage dropped too low near this incident.");
        }

        return new CrashIncident(kind, anchors[0].Timestamp, bugCheck, dumpPath, evidence, notes);
    }

    private static List<CrashSignatureGroup> GroupBySignature(List<CrashIncident> crashes) =>
        crashes
            .Where(c => c.BugCheck is not null)
            .GroupBy(c => c.BugCheck!.Signature, StringComparer.Ordinal)
            .Select(g => new CrashSignatureGroup(g.Key, g.First().BugCheck!.Name, g.ToList()))
            .OrderByDescending(g => g.Count)
            .ThenByDescending(g => g.LastSeen)
            .ToList();

    private static List<EventGroup> GroupEvents(List<DiagnosticEvent> ordered) =>
        ordered
            .Where(e => GroupedKinds.Contains(e.Kind))
            .GroupBy(e => (e.Kind, e.Provider, e.EventId, e.Subject))
            .Select(g => new EventGroup(
                g.Key.Kind,
                g.Key.Provider,
                g.Key.EventId,
                g.Key.Subject,
                g.Count(),
                g.First().Timestamp,
                g.Last().Timestamp))
            .OrderByDescending(g => g.Count)
            .ThenByDescending(g => g.LastSeen)
            .ToList();
}
