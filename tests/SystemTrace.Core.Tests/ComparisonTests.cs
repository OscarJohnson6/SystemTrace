using SystemTrace.Core.Analysis;
using SystemTrace.Core.Models;

namespace SystemTrace.Core.Tests;

public class ComparisonTests
{
    private static readonly DateTimeOffset Pivot = new(2026, 11, 24, 18, 40, 0, TimeSpan.FromHours(-6));

    [Fact]
    public void SnapshotDiffReportsChangedFieldsOnly()
    {
        var before = Snapshot(speed: 3600, collectedAt: Pivot.AddMinutes(-5));
        var after = Snapshot(speed: 2133, collectedAt: Pivot.AddMinutes(5));

        var change = Assert.Single(SnapshotDiff.Compare(before, after));

        Assert.Equal("memoryModules[0].configuredSpeedMts", change.Path);
        Assert.Equal("3600", change.Before);
        Assert.Equal("2133", change.After);
    }

    [Fact]
    public void CountsSplitAtThePivot()
    {
        var history = Enumerable.Range(1, 6).Select(d => Crash(Pivot.AddDays(-10 * d)))
            .Append(Crash(Pivot.AddDays(20)))
            .ToList();

        var comparison = BeforeAfterComparison.Create(history, [Recorded(-60, 30)], Pivot, Pivot.AddDays(30), null, null);

        var finding = Assert.Single(comparison.Findings);
        Assert.Equal(6, finding.CountBefore);
        Assert.Equal(1, finding.CountAfter);
        // One crash in the 30 days after: a rate of 1 per 30 days. Six in the 60 days before: 3 per 30 days.
        Assert.Equal(1, finding.RatePer30DaysAfter!.Value, precision: 6);
        Assert.Equal(3, finding.RatePer30DaysBefore!.Value, precision: 6);
    }

    [Fact]
    public void RatesAreWithheldWhenAPeriodIsTooShortToMeanAnything()
    {
        var history = new List<DiagnosticEvent> { Crash(Pivot.AddDays(-60)) };

        // One day after the change: "zero crashes since" says nothing about an intermittent problem.
        var comparison = BeforeAfterComparison.Create(history, [Recorded(-60, 1)], Pivot, Pivot.AddDays(1), null, null);

        var finding = Assert.Single(comparison.Findings);
        Assert.NotNull(finding.RatePer30DaysBefore);
        Assert.Null(finding.RatePer30DaysAfter);
    }

    [Fact]
    public void TimeWithoutRecordsIsNotTimeWithoutCrashes()
    {
        // Two crashes in 30 recorded days on both sides, but nothing is known about 150 days before the change.
        var history = new[] { -175, -5, 5, 20 }.Select(d => Crash(Pivot.AddDays(d))).ToList();

        var comparison = BeforeAfterComparison.Create(history, [Recorded(-180, -165), Recorded(-15, 30)], Pivot, Pivot.AddDays(30), null, null);

        var finding = Assert.Single(comparison.Findings);
        Assert.Equal(2, finding.RatePer30DaysBefore!.Value, precision: 6);
        Assert.Equal(2, finding.RatePer30DaysAfter!.Value, precision: 6);
        Assert.Equal((180, 30), (comparison.BeforeLength.TotalDays, comparison.BeforeRecorded.TotalDays));
    }

    [Fact]
    public void AFewRecordedDaysInALongPeriodAreStillTooFewForARate()
    {
        var comparison = BeforeAfterComparison.Create([Crash(Pivot.AddDays(-150))], [Recorded(-150, -149), Recorded(-1, 30)], Pivot, Pivot.AddDays(30), null, null);

        Assert.Null(Assert.Single(comparison.Findings).RatePer30DaysBefore);
    }

    [Fact]
    public void EachLogIsMeasuredByItsOwnRecords()
    {
        var program = new DiagnosticEvent("Application Error", "Application", 1000, Pivot.AddDays(-5), EventSeverity.Error, EventKind.ApplicationCrash);

        var comparison = BeforeAfterComparison.Create([program], [Recorded(-60, 30), Recorded(-15, 30, "Application")], Pivot, Pivot.AddDays(30), null, null);

        Assert.Equal(2, Assert.Single(comparison.Findings).RatePer30DaysBefore!.Value, precision: 6);
    }

    [Fact]
    public void AMomentInTheFutureOrBeforeAllRecordsGivesNoNegativePeriod()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => BeforeAfterComparison.Create([], [], Pivot.AddDays(1), Pivot, null, null));
        Assert.Equal(TimeSpan.Zero, BeforeAfterComparison.Create([Crash(Pivot.AddDays(1))], [Recorded(1, 30)], Pivot, Pivot.AddDays(30), null, null).BeforeLength);
    }

    [Fact]
    public void PointInTimeAcceptsDatesTimesAndRelativeSpans()
    {
        var now = Pivot;

        Assert.True(SinceParser.TryParsePointInTime("2026-11-08 14:30", now, out var dateTime));
        Assert.Equal(new DateTimeOffset(2026, 11, 8, 14, 30, 0, now.Offset), dateTime);

        Assert.True(SinceParser.TryParsePointInTime("2026-11-08", now, out var date));
        Assert.Equal(new DateTimeOffset(2026, 11, 8, 0, 0, 0, now.Offset), date);

        Assert.True(SinceParser.TryParsePointInTime("3d", now, out var relative));
        Assert.Equal(now.AddDays(-3), relative);

        Assert.False(SinceParser.TryParsePointInTime("all", now, out _));
    }

    private static LogCoverage Recorded(int fromDay, int toDay, string channel = LogCoverage.CrashLog) =>
        new(channel, Pivot.AddDays(fromDay), Pivot.AddDays(toDay));

    private static DiagnosticEvent Crash(DateTimeOffset time) =>
        new("WER-SystemErrorReporting", "System", 1001, time, EventSeverity.Error, EventKind.BugCheckReport)
        {
            BugCheck = new BugCheck(0x133, 0, 0x500, 0x500, 0),
        };

    private static ConfigurationSnapshot Snapshot(uint speed, DateTimeOffset collectedAt) => new(
        new SystemInfo("PC", null, new OperatingSystemInfo("Windows", null, null, "10.0", "X64"), new CpuInfo(null, 20), new MemoryInfo(null), collectedAt),
        null,
        [new MemoryModule("ChannelA-DIMM2", "DDR4", 34359738368, speed, speed, 1200, "Corsair", "EXAMPLE-DDR4-3600") with { SmbiosSpeedMts = 2133 }],
        []);
}
