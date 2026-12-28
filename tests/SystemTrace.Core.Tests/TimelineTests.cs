using SystemTrace.Core.Analysis;
using SystemTrace.Core.Models;

namespace SystemTrace.Core.Tests;

public class TimelineTests
{
    private static readonly TimeSpan Offset = TimeSpan.FromHours(-6);

    [Theory]
    [InlineData(7, TimelineGranularity.Day)]
    [InlineData(31, TimelineGranularity.Day)]
    [InlineData(90, TimelineGranularity.Week)]
    [InlineData(456, TimelineGranularity.Month)]
    public void GranularityFollowsTheWindow(int days, TimelineGranularity expected)
    {
        Assert.Equal(expected, Timeline.ChooseGranularity(TimeSpan.FromDays(days)));
    }

    [Fact]
    public void EveryDayInRangeGetsABucketIncludingEmptyOnes()
    {
        var from = At(2026, 11, 17, 19, 0);
        var to = At(2026, 11, 24, 19, 0);

        var buckets = Timeline.Build([(At(2026, 11, 20, 8, 0), "Kernel crash")], from, to, TimelineGranularity.Day);

        Assert.Equal(8, buckets.Count);
        Assert.Equal(At(2026, 11, 17, 0, 0), buckets[0].Start);
        Assert.Equal(1, buckets.Single(b => b.Start == At(2026, 11, 20, 0, 0)).Total);
        Assert.Equal(7, buckets.Count(b => b.Total == 0));
    }

    [Fact]
    public void OnlyTimeNoLogCoversIsFolded()
    {
        var buckets = Timeline.Build([(At(2020, 3, 5, 8, 0), "x"), (At(2026, 12, 5, 8, 0), "x")], At(2020, 3, 1, 0, 0), At(2026, 12, 20, 0, 0), TimelineGranularity.Month);
        LogCoverage[] coverage = [new("System", At(2020, 3, 1, 0, 0), At(2020, 5, 10, 0, 0)), new("System", At(2026, 9, 10, 0, 0), At(2026, 12, 20, 0, 0))];

        var folded = Timeline.FoldGaps(buckets, coverage);

        // March to May 2020 and September to December 2026 stay, including the quiet months, with one column between.
        Assert.Equal(8, folded.Count);
        var gap = Assert.Single(folded, b => b.NoRecords);
        Assert.Equal((At(2020, 6, 1, 0, 0), At(2026, 9, 1, 0, 0)), (gap.Start, gap.End));
        Assert.Equal(2, folded.Sum(b => b.Total));
        Assert.Same(buckets, Timeline.FoldGaps(buckets, [])); // Unknown coverage: nothing can be called a gap.
    }

    [Fact]
    public void CountsAreKeptPerCategory()
    {
        var day = At(2026, 11, 24, 0, 0);
        var buckets = Timeline.Build(
            [(day.AddHours(1), "Kernel crash"), (day.AddHours(2), "Kernel crash"), (day.AddHours(3), "Unexplained shutdown")],
            day,
            day.AddHours(23),
            TimelineGranularity.Day);

        var bucket = Assert.Single(buckets);
        Assert.Equal(2, bucket.Counts["Kernel crash"]);
        Assert.Equal(1, bucket.Counts["Unexplained shutdown"]);
        Assert.Equal(3, bucket.Total);
    }

    [Fact]
    public void WeeksStartOnMonday()
    {
        // 2026-11-24 is a Tuesday; its week starts Monday 2026-11-23.
        Assert.Equal(At(2026, 11, 23, 0, 0), Timeline.Floor(At(2026, 11, 24, 15, 0), TimelineGranularity.Week));
        // A Sunday belongs to the week that started six days earlier.
        Assert.Equal(At(2026, 11, 16, 0, 0), Timeline.Floor(At(2026, 11, 22, 15, 0), TimelineGranularity.Week));
    }

    [Fact]
    public void MonthsAlignToTheFirst()
    {
        var buckets = Timeline.Build(
            [(At(2026, 10, 31, 23, 59), "a"), (At(2026, 11, 1, 0, 0), "a")],
            At(2026, 9, 15, 0, 0),
            At(2026, 11, 24, 0, 0),
            TimelineGranularity.Month);

        Assert.Equal([At(2026, 9, 1, 0, 0), At(2026, 10, 1, 0, 0), At(2026, 11, 1, 0, 0)], buckets.Select(b => b.Start));
        Assert.Equal([0, 1, 1], buckets.Select(b => b.Total));
    }

    [Fact]
    public void ItemsOutsideTheRangeAreIgnored()
    {
        var buckets = Timeline.Build(
            [(At(2026, 1, 1, 0, 0), "old")],
            At(2026, 11, 20, 0, 0),
            At(2026, 11, 24, 0, 0),
            TimelineGranularity.Day);

        Assert.All(buckets, b => Assert.Equal(0, b.Total));
    }

    private static DateTimeOffset At(int year, int month, int day, int hour, int minute) =>
        new(year, month, day, hour, minute, 0, Offset);
}
