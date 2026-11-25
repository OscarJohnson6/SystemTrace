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
        WriteFindings(writer, findings, showResolved);
    }

    private static void WriteSources(TextWriter writer, DateTimeOffset? since, IReadOnlyList<EventSourceResult> sources)
    {
        var window = since is { } s ? $"since {TextFormat.DateTime(s)}" : "all recorded history";
        writer.WriteLine($"Showing {window}. Newly collected from:");
        foreach (var source in sources)
        {
            var outcome = source.Status == EventSourceStatus.Read
                ? $"{source.EventCount,5} events read"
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

        var byKind = visible.GroupBy(c => c.Kind).OrderBy(g => g.Key).Select(g => $"{g.Count()} {Describe(g.Key).ToLowerInvariant()}");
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

            var evidence = string.Join(", ", crash.Evidence.Select(e => $"{TextFormat.ShortProvider(e.Provider)} {e.EventId}"));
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
        var crashFindings = findings.Where(f => f.Key.StartsWith("crash:", StringComparison.Ordinal)).OrderByDescending(f => f.Count);
        var eventFindings = findings.Where(f => f.Key.StartsWith("event:", StringComparison.Ordinal)).OrderByDescending(f => f.Count);
        var ordered = findings.Where(f => f.State == FindingState.Recurred)
            .Concat(crashFindings.Where(f => f.State != FindingState.Recurred))
            .Concat(eventFindings.Where(f => f.State != FindingState.Recurred).Take(MaxEventFindings))
            .Where(f => showResolved || f.State != FindingState.Resolved)
            .ToList();

        if (findings.Count == 0)
        {
            return;
        }

        writer.WriteLine("Findings:");
        foreach (var finding in ordered)
        {
            var title = TextFormat.Truncate(finding.Title.Replace("Microsoft-Windows-", string.Empty, StringComparison.Ordinal), 62);
            var span = $"{TextFormat.Date(finding.FirstSeen)} .. {TextFormat.Date(finding.LastSeen)}";
            writer.WriteLine($"  [{finding.ShortId}]  {title,-62} {finding.Count,5}x  {span}");

            if (finding.Resolution is { } resolution)
            {
                var note = resolution.Note is null ? string.Empty : $" ({resolution.Note})";
                writer.WriteLine(finding.State == FindingState.Recurred
                    ? $"            RECURRED: {finding.CountSinceResolved} time(s) since it was resolved on {TextFormat.Date(resolution.ResolvedAt)}{note}"
                    : $"            Resolved on {TextFormat.Date(resolution.ResolvedAt)}{note}");
            }
        }

        var hiddenResolved = showResolved ? 0 : findings.Count(f => f.State == FindingState.Resolved);
        var moreEvents = findings.Count(f => f.Key.StartsWith("event:", StringComparison.Ordinal) && f.State == FindingState.Active) - MaxEventFindings;
        if (moreEvents > 0)
        {
            writer.WriteLine($"  ... and {moreEvents} less frequent event finding(s) (use --json for all).");
        }

        if (hiddenResolved > 0)
        {
            writer.WriteLine($"  {hiddenResolved} resolved finding(s) with nothing new are hidden (--show-resolved to list them).");
        }

        writer.WriteLine();
        writer.WriteLine("  Mark a finding as dealt with: systemtrace resolve <id> [--at 2026-11-08] [--note \"what you did\"]");
        writer.WriteLine("  If it happens again after that date it is flagged RECURRED.");
        writer.WriteLine();
    }

    private static bool IsCoveredByResolution(DateTimeOffset time, Finding? finding) =>
        finding?.Resolution is { } resolution && time <= resolution.ResolvedAt;

    private static string Describe(CrashKind kind) => kind switch
    {
        CrashKind.KernelCrash => "Kernel crash",
        CrashKind.ForcedPowerOff => "Forced power-off",
        CrashKind.UnexplainedShutdown => "Unexplained shutdown",
        _ => kind.ToString(),
    };
}
