using SystemTrace.Core.Models;

namespace SystemTrace.Core.Analysis;

/// <param name="RatePer30DaysBefore">Per 30 days with records; null when there are too few of those for a rate to mean anything.</param>
public sealed record FindingComparison(
    string ShortId,
    string Title,
    int CountBefore,
    int CountAfter,
    double? RatePer30DaysBefore,
    double? RatePer30DaysAfter);

/// <param name="BeforeStart">The earliest record in any log.</param>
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

    /// <summary>
    /// How much of the time before has crash records. Less than <see cref="BeforeLength"/> when SystemTrace wasn't opened
    /// for so long that the system had already deleted its log.
    /// </summary>
    public required TimeSpan BeforeRecorded { get; init; }

    public required TimeSpan AfterRecorded { get; init; }

    /// <param name="coverage">When each log was recorded, so time without records isn't counted as time without crashes.</param>
    public static BeforeAfterComparison Create(
        IReadOnlyList<DiagnosticEvent> history,
        IReadOnlyList<LogCoverage> coverage,
        DateTimeOffset pivot,
        DateTimeOffset now,
        ConfigurationSnapshot? snapshotBefore,
        ConfigurationSnapshot? snapshotAfter)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(pivot, now);
        var start = history.Select(e => e.Timestamp).Concat(coverage.Select(c => c.From)).Append(pivot).Min();
        var analysis = EventAnalyzer.Analyze(history);
        (TimeSpan Before, TimeSpan After) Recorded(string channel) =>
            (LogCoverage.Recorded(coverage, channel, start, pivot), LogCoverage.Recorded(coverage, channel, pivot, now));
        var crashLog = Recorded(LogCoverage.CrashLog);

        var comparisons = new List<FindingComparison>();
        foreach (var group in analysis.Crashes.GroupBy(FindingReview.KeyFor, StringComparer.Ordinal))
        {
            comparisons.Add(Compare(group.Key, FindingReview.TitleFor(group.First()), group.Select(c => c.DetectedAt).ToList(), pivot, crashLog));
        }

        foreach (var group in history
                     .Where(e => EventAnalyzer.RecurringKinds.Contains(e.Kind))
                     .GroupBy(FindingReview.KeyFor, StringComparer.Ordinal))
        {
            comparisons.Add(Compare(group.Key, FindingReview.TitleFor(group.First()), group.Select(e => e.Timestamp).ToList(), pivot, Recorded(group.First().Channel)));
        }

        var changes = snapshotBefore is not null && snapshotAfter is not null
            ? SnapshotDiff.Compare(snapshotBefore, snapshotAfter)
            : [];

        return new BeforeAfterComparison(
            start,
            pivot,
            now,
            comparisons.OrderByDescending(c => c.CountBefore + c.CountAfter).ToList(),
            changes) { BeforeRecorded = crashLog.Before, AfterRecorded = crashLog.After };
    }

    private static FindingComparison Compare(
        string key, string title, List<DateTimeOffset> times, DateTimeOffset pivot, (TimeSpan Before, TimeSpan After) recorded)
    {
        var before = times.Count(t => t <= pivot);
        var after = times.Count - before;
        return new FindingComparison(FindingReview.ShortId(key), title, before, after, Rate(before, recorded.Before), Rate(after, recorded.After));
    }

    private static double? Rate(int count, TimeSpan period) =>
        period < MinimumPeriod ? null : count / period.TotalDays * 30;
}
