using SystemTrace.Core.Analysis;
using SystemTrace.Core.Models;
using SystemTrace.Core.Reporting;

namespace SystemTrace.Cli;

internal static class EventsOutput
{
    private const int MaxEventFindings = 20;

    public static void WriteText(
        TextWriter writer,
        DateTimeOffset? since,
        IReadOnlyList<EventSourceResult> sources,
        EventAnalysis analysis,
        IReadOnlyList<Finding> findings,
        bool showResolved)
    {
        WriteSources(writer, since, sources);

        var byKey = findings.ToDictionary(f => f.Key, StringComparer.Ordinal);
        WriteCrashes(writer, analysis.Crashes, byKey, showResolved);
        WriteHardwareTests(writer, analysis.HardwareTests);
        WriteFindings(writer, findings, showResolved);
    }

    private static void WriteHardwareTests(TextWriter writer, IReadOnlyList<DiagnosticEvent> tests)
    {
        if (tests.Count == 0)
        {
            return;
        }

        writer.WriteLine("Hardware tests, newest first:");
        foreach (var test in tests.Select(e => (e.Timestamp, Result: e.Test!)))
        {
            var outcome = test.Result.Outcome switch
            {
                TestOutcome.Passed => "PASSED",
                TestOutcome.Failed => "FAILED",
                _ => test.Result.FoundErrors ? "STOPPED after finding errors" : "STOPPED",
            };
            writer.WriteLine($"  {TextFormat.DateTime(test.Timestamp)}  {test.Result.TestName}: {outcome}  ({test.Result.Summary})");
        }

        writer.WriteLine("  A failed test is the hardware reporting its own fault; Windows Memory Diagnostic doesn't say which module.");
        writer.WriteLine();
    }

    // Resolved and ignored findings are hidden unless asked for; recurred ones never are.
    private static bool IsHidden(Finding finding) => finding.State is FindingState.Resolved or FindingState.Ignored;

    private static void WriteSources(TextWriter writer, DateTimeOffset? since, IReadOnlyList<EventSourceResult> sources)
    {
        var window = since is { } s ? $"since {TextFormat.DateTime(s)}" : "all recorded history";
        writer.WriteLine($"Showing {window}. Newly collected from:");
        foreach (var source in sources)
        {
            var outcome = source.Status == EventSourceStatus.Read
                ? $"{source.EventCount,5} events read{(source.Detail is null ? string.Empty : $". {source.Detail}")}"
                : $"{source.Status}: {source.Detail}";
            writer.WriteLine($"  {source.Source,-45} {outcome}");
        }

        writer.WriteLine();
    }

    private static void WriteCrashes(
        TextWriter writer, IReadOnlyList<CrashIncident> crashes, Dictionary<string, Finding> findings, bool showResolved)
    {
        // An incident is hidden when its finding was resolved after it happened; anything after the resolution stays visible.
        var visible = crashes
            .Where(c => showResolved || !IsCoveredByResolution(c.DetectedAt, findings.GetValueOrDefault(FindingReview.KeyFor(c))))
            .OrderByDescending(c => c.DetectedAt)
            .ToList();
        var hidden = crashes.Count - visible.Count;

        var byKind = visible.GroupBy(c => c.Kind).OrderBy(g => g.Key).Select(g => CrashKindText.Count(g.Key, g.Count()));
        writer.WriteLine(visible.Count == 0
            ? "Crashes and unexpected shutdowns: none"
            : $"Crashes and unexpected shutdowns: {visible.Count} ({string.Join(", ", byKind)}), newest first");

        foreach (var crash in visible)
        {
            var summary = crash.BugCheck?.ToString() ?? string.Empty;
            writer.WriteLine($"  {TextFormat.DateTime(crash.DetectedAt)}  {Describe(crash.Kind),-21} {summary}");
            foreach (var note in crash.Notes)
            {
                writer.WriteLine($"      - {note}");
            }

            var evidence = string.Join(", ", crash.Evidence.Select(e => PlainText.Source(TextFormat.ShortProvider(e.Provider), e.EventId)));
            writer.WriteLine($"      Evidence: {evidence}");
        }

        if (hidden > 0)
        {
            writer.WriteLine($"  {hidden} older incident(s) belong to resolved findings and are hidden (--show-resolved to include them).");
        }

        if (visible.Count > 0)
        {
            // The general meaning of each kind, once, instead of on every incident.
            writer.WriteLine();
            writer.WriteLine("  What these mean:");
            foreach (var kind in visible.Select(c => c.Kind).Distinct().Order())
            {
                writer.WriteLine($"    {Describe(kind)}: {ReportBuilder.Definitions[kind.ToString()]}");
            }

            writer.WriteLine($"    Times: {ReportBuilder.Definitions["detectedAt"]}");
        }

        writer.WriteLine();
    }

    private static void WriteFindings(TextWriter writer, IReadOnlyList<Finding> findings, bool showResolved)
    {
        // Recurred first: something the user believed was fixed has happened again.
        // Then failed hardware tests (confirmed evidence), then crashes, then other events.
        var testFindings = findings.Where(f => f.Key.StartsWith("test:", StringComparison.Ordinal));
        var crashFindings = findings.Where(f => f.Key.StartsWith("crash:", StringComparison.Ordinal)).OrderByDescending(f => f.Count);
        var eventFindings = findings.Where(f => f.Key.StartsWith("event:", StringComparison.Ordinal)).OrderByDescending(f => f.Count);
        var ordered = findings.Where(f => f.State == FindingState.Recurred)
            .Concat(testFindings.Where(f => f.State != FindingState.Recurred))
            .Concat(crashFindings.Where(f => f.State != FindingState.Recurred))
            .Concat(eventFindings.Where(f => f.State != FindingState.Recurred).Take(MaxEventFindings))
            .Where(f => showResolved || !IsHidden(f))
            .ToList();

        if (findings.Count == 0)
        {
            return;
        }

        writer.WriteLine("Findings:");
        foreach (var finding in ordered)
        {
            var title = TextFormat.Truncate(finding.Title.Replace("Microsoft-Windows-", string.Empty, StringComparison.Ordinal), 62);
            // A comma, not "..": the two dates are separate occurrences, not a continuous period.
            var span = finding.FirstSeen.Date == finding.LastSeen.Date
                ? TextFormat.Date(finding.FirstSeen)
                : $"{TextFormat.Date(finding.FirstSeen)}, {TextFormat.Date(finding.LastSeen)}";
            writer.WriteLine($"  [{finding.ShortId}]  {title,-62} {finding.Count,5}x  {span}");

            if (finding.Resolution is { } resolution)
            {
                var note = resolution.Note is null ? string.Empty : $" ({resolution.Note})";
                writer.WriteLine(finding.State switch
                {
                    FindingState.Recurred => $"            RECURRED: {finding.CountSinceResolved} time(s) since it was resolved on {TextFormat.Date(resolution.ResolvedAt)}{note}",
                    FindingState.Ignored => $"            Ignored since {TextFormat.Date(resolution.ResolvedAt)}{note}",
                    _ => $"            Resolved on {TextFormat.Date(resolution.ResolvedAt)}{note}",
                });
            }
        }

        var hiddenResolved = showResolved ? 0 : findings.Count(IsHidden);
        var moreEvents = findings.Count(f => f.Key.StartsWith("event:", StringComparison.Ordinal) && f.State == FindingState.Active) - MaxEventFindings;
        if (moreEvents > 0)
        {
            writer.WriteLine($"  ... and {moreEvents} less frequent event finding(s) (use --json for all).");
        }

        if (hiddenResolved > 0)
        {
            writer.WriteLine($"  {hiddenResolved} resolved or ignored finding(s) are hidden (--show-resolved to list them).");
        }

        writer.WriteLine();
        writer.WriteLine("  Fixed it?          systemtrace resolve <id> [--at 2026-11-08] [--note \"what you did\"]  (flagged RECURRED if it happens again)");
        writer.WriteLine("  Known and harmless? systemtrace ignore <id> [--note \"why\"]  (hidden, never flagged)");
        writer.WriteLine();
    }

    private static bool IsCoveredByResolution(DateTimeOffset time, Finding? finding) =>
        finding?.Resolution is { } resolution && (resolution.Kind == ResolutionKind.Ignored || time <= resolution.ResolvedAt);

    private static string Describe(CrashKind kind) => CrashKindText.Describe(kind);
}
