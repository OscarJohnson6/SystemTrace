using SystemTrace.Core.Models;

namespace SystemTrace.Core.Analysis;

/// <summary>
/// One distinct kind of event within a period: e.g. "WHEA-Logger 17, PCI Express Root Port (DEV_1234), 1,880 times".
/// </summary>
/// <param name="Subject">What it was about (device, application, service), when the event says.</param>
public sealed record BreakdownRow(
    EventKind Kind,
    string Provider,
    int EventId,
    string? Subject,
    int Count,
    DateTimeOffset First,
    DateTimeOffset Last);

/// <summary>What exactly a chart bar counts: its events split by source, event ID and subject. Pure, so it's tested.</summary>
public static class EventBreakdown
{
    /// <param name="start">Inclusive.</param>
    /// <param name="end">Exclusive, like a chart bucket's end.</param>
    /// <param name="kinds">The kinds the chart shows; others are ignored.</param>
    /// <returns>Most frequent first.</returns>
    public static IReadOnlyList<BreakdownRow> Build(
        IEnumerable<DiagnosticEvent> events, DateTimeOffset start, DateTimeOffset end, IReadOnlySet<EventKind> kinds) =>
        events
            .Where(e => e.Timestamp >= start && e.Timestamp < end && kinds.Contains(e.Kind))
            .GroupBy(e => (e.Kind, e.Provider, e.EventId, e.Subject))
            .Select(g => new BreakdownRow(
                g.Key.Kind, g.Key.Provider, g.Key.EventId, g.Key.Subject, g.Count(), g.Min(e => e.Timestamp), g.Max(e => e.Timestamp)))
            .OrderByDescending(r => r.Count)
            .ThenBy(r => r.First)
            .ToList();
}
