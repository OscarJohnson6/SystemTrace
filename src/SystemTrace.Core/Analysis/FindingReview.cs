using System.Security.Cryptography;
using System.Text;
using SystemTrace.Core.Models;

namespace SystemTrace.Core.Analysis;

/// <summary>
/// Turns an analysis into findings and applies the user's resolutions. Everything stays
/// collected; resolution only changes what is shown by default, and a resolved finding that
/// occurs again is flagged as recurred instead of staying hidden.
/// </summary>
public static class FindingReview
{
    public static string CrashSignatureKey(string signature) => $"crash:{signature}";

    public static string CrashKindKey(CrashKind kind) => $"crash:{kind}";

    public static string EventKey(EventKind kind, string provider, int eventId, string? subject) =>
        $"event:{kind}|{provider}|{eventId}|{subject}";

    /// <summary>One finding per test type for tests that found errors, e.g. "test:Windows Memory Diagnostic".</summary>
    public static string TestKey(string testName) => $"test:{testName}";

    /// <summary>The finding an incident belongs to: its stop-code signature, or its kind when there is no stop code.</summary>
    public static string KeyFor(CrashIncident crash) =>
        crash.BugCheck is { } bugCheck ? CrashSignatureKey(bugCheck.Signature) : CrashKindKey(crash.Kind);

    public static string ShortId(string key) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..6];

    public static IReadOnlyList<Finding> Review(
        EventAnalysis analysis,
        IEnumerable<DiagnosticEvent> events,
        IReadOnlyDictionary<string, FindingResolution> resolutions)
    {
        var findings = new List<Finding>();

        // Every incident is a finding occurrence: kernel crashes by signature, the rest by kind.
        foreach (var group in analysis.Crashes.GroupBy(KeyFor, StringComparer.Ordinal))
        {
            findings.Add(Create(group.Key, TitleFor(group.First()), group.Select(c => c.DetectedAt).ToList(), resolutions));
        }

        // A hardware test that found errors is confirmed evidence. Passed tests aren't findings: there's nothing to act on.
        var eventList = events as IReadOnlyCollection<DiagnosticEvent> ?? events.ToList();
        foreach (var group in eventList
                     .Where(e => e.Test is { FoundErrors: true })
                     .GroupBy(e => e.Test!.TestName, StringComparer.Ordinal))
        {
            findings.Add(Create(TestKey(group.Key), $"{group.Key} found errors", group.Select(e => e.Timestamp).ToList(), resolutions));
        }

        var occurrences = eventList
            .GroupBy(KeyFor, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(e => e.Timestamp).ToList(), StringComparer.Ordinal);

        foreach (var group in analysis.EventGroups)
        {
            var key = EventKey(group.Kind, group.Provider, group.EventId, group.Subject);
            findings.Add(Create(
                key,
                EventTitle(group.Kind, group.Provider, group.EventId, group.Subject),
                occurrences.GetValueOrDefault(key) ?? [group.FirstSeen, group.LastSeen],
                resolutions));
        }

        return findings;
    }

    public static string KeyFor(DiagnosticEvent e) => EventKey(e.Kind, e.Provider, e.EventId, e.Subject);

    public static string TitleFor(CrashIncident crash) =>
        crash.BugCheck is { } bugCheck
            ? $"{bugCheck.Signature} {bugCheck.Name ?? "UNKNOWN"}"
            : crash.Kind switch
            {
                CrashKind.ForcedPowerOff => "Forced power-offs",
                CrashKind.UnexplainedShutdown => "Unexplained shutdowns",
                _ => crash.Kind.ToString(),
            };

    public static string TitleFor(DiagnosticEvent e) => EventTitle(e.Kind, e.Provider, e.EventId, e.Subject);

    private static string EventTitle(EventKind kind, string provider, int eventId, string? subject) =>
        $"{kind} {PlainText.Source(provider, eventId)}" + (subject is null ? string.Empty : $" {subject}");

    private static Finding Create(
        string key,
        string title,
        List<DateTimeOffset> times,
        IReadOnlyDictionary<string, FindingResolution> resolutions)
    {
        var resolution = resolutions.GetValueOrDefault(key);
        var sinceResolved = resolution is null ? 0 : times.Count(t => t > resolution.ResolvedAt);
        var state = resolution is null ? FindingState.Active
            : resolution.Kind == ResolutionKind.Ignored ? FindingState.Ignored
            : sinceResolved > 0 ? FindingState.Recurred
            : FindingState.Resolved;

        return new Finding(key, ShortId(key), title, times.Count, times.Min(), times.Max(), state, resolution, sinceResolved);
    }
}
