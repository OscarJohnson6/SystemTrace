namespace SystemTrace.Core.Analysis;

public enum TimelineGranularity
{
    Day,
    Week,
    Month,
}

/// <summary>One bar of a timeline: how many occurrences of each category fell in [Start, End).</summary>
public sealed record TimelineBucket(DateTimeOffset Start, DateTimeOffset End, IReadOnlyDictionary<string, int> Counts)
{
    public int Total => Counts.Values.Sum();
}

/// <summary>
/// Counts occurrences per day, week or month, for charts. Every bucket in the range is returned,
/// including empty ones: a quiet week is information too.
/// </summary>
public static class Timeline
{
    /// <summary>Days up to a month, weeks up to about four months, months beyond that: roughly 5 to 30 bars.</summary>
    public static TimelineGranularity ChooseGranularity(TimeSpan span) =>
        span <= TimeSpan.FromDays(31) ? TimelineGranularity.Day
        : span <= TimeSpan.FromDays(120) ? TimelineGranularity.Week
        : TimelineGranularity.Month;

    /// <summary>
    /// Buckets are aligned to calendar boundaries in <paramref name="from"/>'s UTC offset (midnight,
    /// Monday, the 1st), so they match what a person means by "that day" or "that month".
    /// </summary>
    public static IReadOnlyList<TimelineBucket> Build(
        IEnumerable<(DateTimeOffset Time, string Category)> items,
        DateTimeOffset from,
        DateTimeOffset to,
        TimelineGranularity granularity)
    {
        if (to < from)
        {
            return [];
        }

        var starts = new List<DateTimeOffset>();
        for (var start = Floor(from, granularity); start <= to; start = Next(start, granularity))
        {
            starts.Add(start);
        }

        var end = Next(starts[^1], granularity);
        var counts = starts.Select(_ => new Dictionary<string, int>(StringComparer.Ordinal)).ToList();
        foreach (var (time, category) in items)
        {
            var local = time.ToOffset(from.Offset);
            if (local < starts[0] || local >= end)
            {
                continue;
            }

            // The last bucket that starts at or before this time.
            var index = starts.BinarySearch(local);
            var bucket = counts[index >= 0 ? index : ~index - 1];
            bucket[category] = bucket.GetValueOrDefault(category) + 1;
        }

        return starts.Select((start, i) => new TimelineBucket(start, Next(start, granularity), counts[i])).ToList();
    }

    public static DateTimeOffset Floor(DateTimeOffset time, TimelineGranularity granularity)
    {
        var day = new DateTimeOffset(time.Year, time.Month, time.Day, 0, 0, 0, time.Offset);
        return granularity switch
        {
            // Weeks start on Monday (ISO 8601). DayOfWeek numbers Sunday as 0.
            TimelineGranularity.Week => day.AddDays(-(((int)day.DayOfWeek + 6) % 7)),
            TimelineGranularity.Month => new DateTimeOffset(time.Year, time.Month, 1, 0, 0, 0, time.Offset),
            _ => day,
        };
    }

    private static DateTimeOffset Next(DateTimeOffset start, TimelineGranularity granularity) => granularity switch
    {
        TimelineGranularity.Week => start.AddDays(7),
        TimelineGranularity.Month => start.AddMonths(1),
        _ => start.AddDays(1),
    };
}
