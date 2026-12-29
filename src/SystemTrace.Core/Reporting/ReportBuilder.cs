using System.Globalization;
using SystemTrace.Core.Analysis;
using SystemTrace.Core.Models;

namespace SystemTrace.Core.Reporting;

public static class ReportBuilder
{
    /// <summary>3: shorter. Zero-valued evidence data, repeated times, routine changes and drivers shared by all dumps are condensed. 2: added findings (with the user's resolutions) and user notes.</summary>
    public const int SchemaVersion = 3;

    public static IReadOnlyDictionary<string, string> Definitions { get; } = new Dictionary<string, string>
    {
        ["null"] = "A null value means the operating system did not report it. SystemTrace never estimates or invents missing values.",
        ["eventSources"] = "Every log SystemTrace tried to read and the outcome. A log that could not be read is not evidence that nothing happened.",
        ["eventSources.eventCount"] = "Records read from that log for this report. Records read earlier come from the saved history and aren't counted again, so 0 means nothing new, not an empty log.",
        ["logCoverage"] = "The periods each log was collected for without anything missing, from all of history. Nothing is known about the time outside them, so no crash there doesn't mean none happened. Crashes are in the System log.",
        ["eventSources.oldestRecord"] = "The oldest record of any kind the system still had in that log. Older ones may be in the saved history.",
        ["detectedAt"] = "When the system recorded the incident, normally during the boot after the failure. The failure itself happened shortly before.",
        ["evidence"] = "The original log records grouped into an incident, with their record IDs, so each finding can be checked in Event Viewer. Data fields whose value was 0, false or empty are left out.",
        ["grouping"] = string.Create(
            CultureInfo.InvariantCulture,
            $"Records within {EventAnalyzer.IncidentWindow.TotalMinutes:0} minutes of the same restart are grouped into one incident. Grouping shows they occurred together, not that one caused another."),
        [nameof(CrashKind.KernelCrash)] = "Windows recorded a stop code (a blue screen). The crash is confirmed; its root cause is not.",
        [nameof(CrashKind.ForcedPowerOff)] = "No stop code, and the power button was held to turn the system off. Usually means the system had stopped responding.",
        [nameof(CrashKind.UnexplainedShutdown)] = "No stop code and no power-button press. Consistent with power loss (e.g. a failing power supply), a hard hang, or a crash the system could not record. The logs cannot distinguish these.",
        ["signature"] = "Crashes with the same signature have the same stop code and, for stop codes where the first parameter names the failure subtype (such as 0x1A and 0x133), the same subtype. Matching signatures suggest a recurring cause but do not identify it.",
        ["bugCheck.parameters"] = "Stop-code parameters are hex strings because their 64-bit values exceed what many JSON readers can represent exactly as numbers.",
        ["recurringEvents"] = "Repeated events that are not crashes, grouped by kind and subject. Only counts and dates are included, not each record.",
        ["findings"] = "Everything recurring the user can act on: crash signatures, unexplained shutdowns, and repeated events. Counts cover the report window.",
        [nameof(FindingState.Active)] = "A finding the user has not marked as dealt with.",
        [nameof(FindingState.Resolved)] = "The user marked this finding as dealt with as of resolution.resolvedAt, and it has not occurred since.",
        [nameof(FindingState.Recurred)] = "The user marked this finding as dealt with, but it has occurred again since (countSinceResolved). The resolution did not stop it.",
        ["crashDumps"] = "Crash dump files analyzed by SystemTrace. 'header' is what Windows wrote into the dump at the crash (stop code, crash time, build, loaded drivers). header.loadedDrivers lists only the drivers that aren't in driversInEveryDump, unless that list is empty. 'debugger' is the Windows debugger's !analyze interpretation: where the crash surfaced, which is often but not always the cause; a blamed kernel (nt) usually means a driver or faulty hardware corrupted something first.",
        ["changes"] = "Updates, drivers, services and programs the system logged as installed or removed. Repeats are grouped: many programs register their driver every time they start, so totalCount can be large. firstSeen covers all stored history; atLogStart means the logs don't reach back far enough to know when it really first appeared. earlierVersion is the version of the same thing logged before; null means none was logged, not that it is new. countInPeriod is how often it was logged in the report window, and latestTimes the newest of those (at most 5); null means it was logged once, at firstSeen. Programs installed without Windows Installer aren't logged, but their drivers and services are.",
        ["routineChanges"] = "Defender definitions, Store apps and similar updates: how many, and the newest 20. The rest are left out to keep the file short.",
        ["userNotes"] = "Changes and observations the user recorded, such as hardware or BIOS changes, with when they happened.",
        ["memoryModules.configuredVoltageMillivolts"] = "As reported by the firmware. Some boards report the module default (1200 mV for DDR4) even when an XMP profile applies a higher voltage.",
        ["memoryModules.smbiosSpeedMts"] = "The firmware's SMBIOS speed field. Nominally the module's maximum, but some boards report the current speed instead, so do not treat it as a rating; configuredSpeedMts is the running speed.",
    };

    public static DiagnosticReport Build(
        ConfigurationSnapshot configuration,
        EventCollectionResult events,
        EventAnalysis analysis,
        IReadOnlyList<Finding> findings,
        IReadOnlyList<UserNote> notes,
        string toolVersion,
        DateTimeOffset generatedAt,
        bool redacted)
    {
        // Number oldest-first so IDs read as a timeline; references below use the same map.
        var ordered = analysis.Crashes.OrderBy(c => c.DetectedAt).ToList();
        // By reference: two incidents can be value-equal records yet still be different crashes.
        var ids = new Dictionary<CrashIncident, string>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < ordered.Count; i++)
        {
            ids[ordered[i]] = string.Create(CultureInfo.InvariantCulture, $"CRASH-{i + 1:000}");
        }

        var crashes = ordered.Select(c => new ReportCrash(
                ids[c],
                c.Kind,
                c.DetectedAt,
                c.BugCheck,
                c.DumpPath,
                c.Notes,
                c.Evidence.Select(ToEvidence).ToList()))
            .ToList();

        var signatures = analysis.CrashSignatures.Select(s => new ReportSignature(
                s.Signature,
                s.Name,
                s.Count,
                s.FirstSeen,
                s.LastSeen,
                s.Incidents.OrderBy(i => i.DetectedAt).Select(i => ids[i]).ToList()))
            .ToList();

        return new DiagnosticReport(
            SchemaVersion,
            new ReportTool("SystemTrace", toolVersion),
            generatedAt,
            new ReportWindow(events.Since, generatedAt),
            redacted,
            Definitions,
            configuration,
            events.Sources,
            crashes,
            signatures,
            analysis.EventGroups,
            findings,
            notes);
    }

    private static ReportEvidence ToEvidence(DiagnosticEvent e) =>
        new(e.Provider, e.Channel, e.EventId, e.RecordId, e.Timestamp, e.Severity, e.Kind, e.Message, ReportChanges.WithValue(e.Data));
}
