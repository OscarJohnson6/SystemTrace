using SystemTrace.Core.Models;

namespace SystemTrace.Core.Analysis;

/// <param name="RatePer30DaysBefore">Null when the period is too short for a rate to mean anything.</param>
public sealed record FindingComparison(
    string ShortId,
    string Title,
    int CountBefore,
    int CountAfter,
    double? RatePer30DaysBefore,
    double? RatePer30DaysAfter);

/// <param name="BeforeStart">The earliest recorded event, i.e. how far back observation goes.</param>
public sealed record BeforeAfterComparison(
    DateTimeOffset BeforeStart,
    DateTimeOffset Pivot,
    DateTimeOffset AfterEnd,
    IReadOnlyList<FindingComparison> Findings,
    IReadOnlyList<ConfigurationChange> ConfigurationChanges)
{
    /// <summary>
    /// Below this, a period is too short to compare rates: an intermittent crash can easily go a week
    /// without occurring, so "zero since the change" would be meaningless.
    /// </summary>
    public static readonly TimeSpan MinimumPeriod = TimeSpan.FromDays(14);

    public TimeSpan BeforeLength => Pivot - BeforeStart;

    public TimeSpan AfterLength => AfterEnd - Pivot;

    public static BeforeAfterComparison Create(
        IReadOnlyList<DiagnosticEvent> history,
        DateTimeOffset pivot,
        DateTimeOffset now,
        ConfigurationSnapshot? snapshotBefore,
        ConfigurationSnapshot? snapshotAfter)
    {
        var start = history.Count == 0 ? pivot : history.Min(e => e.Timestamp);
        var analysis = EventAnalyzer.Analyze(history);
        var beforeLength = pivot - start;
        var afterLength = now - pivot;

        var comparisons = new List<FindingComparison>();
        foreach (var group in analysis.Crashes.GroupBy(FindingReview.KeyFor, StringComparer.Ordinal))
        {
            comparisons.Add(Compare(group.Key, FindingReview.TitleFor(group.First()), group.Select(c => c.DetectedAt).ToList(), pivot, beforeLength, afterLength));
        }

        foreach (var group in history
                     .Where(e => EventAnalyzer.RecurringKinds.Contains(e.Kind))
                     .GroupBy(FindingReview.KeyFor, StringComparer.Ordinal))
        {
            comparisons.Add(Compare(group.Key, FindingReview.TitleFor(group.First()), group.Select(e => e.Timestamp).ToList(), pivot, beforeLength, afterLength));
        }

        var changes = snapshotBefore is not null && snapshotAfter is not null
            ? SnapshotDiff.Compare(snapshotBefore, snapshotAfter)
            : [];

        return new BeforeAfterComparison(
            start,
            pivot,
            now,
            comparisons.OrderByDescending(c => c.CountBefore + c.CountAfter).ToList(),
            changes);
    }

    private static FindingComparison Compare(
        string key, string title, List<DateTimeOffset> times, DateTimeOffset pivot, TimeSpan beforeLength, TimeSpan afterLength)
    {
        var before = times.Count(t => t <= pivot);
        var after = times.Count - before;
        return new FindingComparison(FindingReview.ShortId(key), title, before, after, Rate(before, beforeLength), Rate(after, afterLength));
    }

    private static double? Rate(int count, TimeSpan period) =>
        period < MinimumPeriod ? null : count / period.TotalDays * 30;
}
