using SystemTrace.Core.Models;
using SystemTrace.Core.Reporting;

namespace SystemTrace.Cli;

internal static class EventsOutput
{
    private const int MaxEventGroups = 20;

    public static void WriteText(TextWriter writer, EventCollectionResult collection, EventAnalysis analysis)
    {
        WriteSources(writer, collection);
        WriteCrashes(writer, analysis.Crashes);
        WriteSignatures(writer, analysis.CrashSignatures);
        WriteEventGroups(writer, analysis.EventGroups);
    }

    private static void WriteSources(TextWriter writer, EventCollectionResult collection)
    {
        var window = collection.Since is { } since ? $"since {TextFormat.DateTime(since)}" : "all available history";
        writer.WriteLine($"Event sources ({window}):");
        foreach (var source in collection.Sources)
        {
            var outcome = source.Status == EventSourceStatus.Read
                ? $"{source.EventCount,5} matching events"
                : $"{source.Status}: {source.Detail}";
            writer.WriteLine($"  {source.Source,-45} {outcome}");
        }

        writer.WriteLine();
    }

    private static void WriteCrashes(TextWriter writer, IReadOnlyList<CrashIncident> crashes)
    {
        var byKind = crashes.GroupBy(c => c.Kind).OrderBy(g => g.Key).Select(g => $"{g.Count()} {Describe(g.Key).ToLowerInvariant()}");
        writer.WriteLine(crashes.Count == 0
            ? "Crashes and unexpected shutdowns: none"
            : $"Crashes and unexpected shutdowns: {crashes.Count} ({string.Join(", ", byKind)}), newest first");
        foreach (var crash in crashes.OrderByDescending(c => c.DetectedAt))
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

        if (crashes.Count > 0)
        {
            // The general meaning of each kind, once, instead of on every incident.
            writer.WriteLine();
            writer.WriteLine("  What these mean:");
            foreach (var kind in crashes.Select(c => c.Kind).Distinct().Order())
            {
                writer.WriteLine($"    {Describe(kind)}: {ReportBuilder.Definitions[kind.ToString()]}");
            }

            writer.WriteLine($"    Times: {ReportBuilder.Definitions["detectedAt"]}");
        }

        writer.WriteLine();
    }

    private static void WriteSignatures(TextWriter writer, IReadOnlyList<CrashSignatureGroup> signatures)
    {
        if (signatures.Count == 0)
        {
            return;
        }

        writer.WriteLine("Crash signatures:");
        foreach (var group in signatures)
        {
            var span = group.Count == 1
                ? TextFormat.Date(group.FirstSeen)
                : $"{TextFormat.Date(group.FirstSeen)} .. {TextFormat.Date(group.LastSeen)}";
            var recurring = group.Count > 1 ? "  RECURRING" : string.Empty;
            writer.WriteLine($"  {group.Signature,-16} {group.Name ?? "UNKNOWN",-34} {group.Count,3}x  {span}{recurring}");
        }

        writer.WriteLine();
    }

    private static void WriteEventGroups(TextWriter writer, IReadOnlyList<EventGroup> groups)
    {
        if (groups.Count == 0)
        {
            return;
        }

        writer.WriteLine("Other events (most frequent first):");
        foreach (var group in groups.Take(MaxEventGroups))
        {
            var source = $"{TextFormat.ShortProvider(group.Provider)} {group.EventId}";
            writer.WriteLine(
                $"  {group.Count,5}x  {group.Kind,-22} {source,-30} {Truncate(group.Subject ?? "-", 40),-40} {TextFormat.Date(group.FirstSeen)} .. {TextFormat.Date(group.LastSeen)}");
        }

        if (groups.Count > MaxEventGroups)
        {
            writer.WriteLine($"  ... and {groups.Count - MaxEventGroups} less frequent groups (use --json for all).");
        }

        writer.WriteLine();
    }

    private static string Truncate(string text, int length) =>
        text.Length <= length ? text : string.Concat(text.AsSpan(0, length - 3), "...");

    private static string Describe(CrashKind kind) => kind switch
    {
        CrashKind.KernelCrash => "Kernel crash",
        CrashKind.ForcedPowerOff => "Forced power-off",
        CrashKind.UnexplainedShutdown => "Unexplained shutdown",
        _ => kind.ToString(),
    };
}
