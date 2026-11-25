using SystemTrace.Core.Analysis;
using SystemTrace.Core.Models;

namespace SystemTrace.Core.Tests;

public class FindingReviewTests
{
    private static readonly DateTimeOffset Start = new(2026, 7, 1, 12, 0, 0, TimeSpan.FromHours(-5));
    private static readonly string Device = @"PCI\VEN_8086&DEV_1234&SUBSYS_00000000&REV_F0";

    [Fact]
    public void UnresolvedFindingIsActive()
    {
        var finding = ReviewWhea(days: [0, 10, 20], resolvedOnDay: null);

        Assert.Equal(FindingState.Active, finding.State);
        Assert.Equal(3, finding.Count);
    }

    [Fact]
    public void ResolvedFindingWithNothingNewStaysResolved()
    {
        var finding = ReviewWhea(days: [0, 10, 20], resolvedOnDay: 30);

        Assert.Equal(FindingState.Resolved, finding.State);
        Assert.Equal(0, finding.CountSinceResolved);
    }

    [Fact]
    public void OccurrenceAfterResolutionMeansRecurred()
    {
        // The case that matters: the user believed it was fixed (say, by a new PSU), and it happened again.
        var finding = ReviewWhea(days: [0, 10, 20, 40, 41], resolvedOnDay: 30);

        Assert.Equal(FindingState.Recurred, finding.State);
        Assert.Equal(2, finding.CountSinceResolved);
        Assert.Equal(5, finding.Count);
    }

    [Fact]
    public void CrashesWithoutStopCodeShareOneFindingAndKernelCrashesGroupBySignature()
    {
        var events = new[]
        {
            Restart(Start, null),
            Restart(Start.AddDays(1), null),
            Restart(Start.AddDays(2), new BugCheck(0x1A, 0x41792, 1, 0, 0)),
        };

        var findings = FindingReview.Review(EventAnalyzer.Analyze(events), events, new Dictionary<string, FindingResolution>());

        Assert.Equal(2, findings.Single(f => f.Key == "crash:UnexplainedShutdown").Count);
        Assert.Equal(1, findings.Single(f => f.Key == "crash:0x1A/0x41792").Count);
    }

    [Fact]
    public void IgnoredFindingStaysIgnoredHoweverOftenItContinues()
    {
        // TracingSessionFailure-style noise: ignoring it must not turn into a RECURRED alert.
        var key = FindingReview.EventKey(EventKind.HardwareError, "Microsoft-Windows-WHEA-Logger", 17, Device);
        var events = Enumerable.Range(0, 50).Select(d => new DiagnosticEvent(
            "Microsoft-Windows-WHEA-Logger", "System", 17, Start.AddDays(d), EventSeverity.Warning, EventKind.HardwareError) { Subject = Device }).ToList();
        var resolutions = new Dictionary<string, FindingResolution>
        {
            [key] = new(key, Start.AddDays(10), "Known noise") { Kind = ResolutionKind.Ignored },
        };

        var finding = Assert.Single(FindingReview.Review(EventAnalyzer.Analyze(events), events, resolutions));

        Assert.Equal(FindingState.Ignored, finding.State);
        Assert.Equal(50, finding.Count);
    }

    [Fact]
    public void FailedHardwareTestsAreAFindingAndPassedOnesAreNot()
    {
        var failed = new HardwareTestResult("Windows Memory Diagnostic", TestOutcome.Failed, 1, "12 passes, 1 bad page");
        var aborted = new HardwareTestResult("Windows Memory Diagnostic", TestOutcome.Aborted, 1, "4 passes, 1 bad page");
        var passed = new HardwareTestResult("Windows Memory Diagnostic", TestOutcome.Passed, 0, "12 passes, 0 bad pages");
        var events = new[] { Test(0, failed), Test(1, aborted), Test(2, passed) };

        var analysis = EventAnalyzer.Analyze(events);
        var finding = Assert.Single(FindingReview.Review(analysis, events, new Dictionary<string, FindingResolution>()));

        Assert.Equal("test:Windows Memory Diagnostic", finding.Key);
        Assert.Equal(2, finding.Count);
        Assert.Equal(3, analysis.HardwareTests.Count);
        Assert.Equal(passed, analysis.HardwareTests[0].Test);
    }

    [Fact]
    public void ShortIdIsStableAndShort()
    {
        var id = FindingReview.ShortId("crash:0x1A/0x41792");

        Assert.Equal(6, id.Length);
        Assert.Equal(id, FindingReview.ShortId("crash:0x1A/0x41792"));
        Assert.NotEqual(id, FindingReview.ShortId("crash:0x133/0x0"));
    }

    private static Finding ReviewWhea(int[] days, int? resolvedOnDay)
    {
        var events = days.Select(d => new DiagnosticEvent(
                "Microsoft-Windows-WHEA-Logger", "System", 17, Start.AddDays(d), EventSeverity.Warning, EventKind.HardwareError) { Subject = Device })
            .ToList();
        var key = FindingReview.EventKey(EventKind.HardwareError, "Microsoft-Windows-WHEA-Logger", 17, Device);
        var resolutions = new Dictionary<string, FindingResolution>();
        if (resolvedOnDay is { } day)
        {
            resolutions[key] = new FindingResolution(key, Start.AddDays(day), "Replaced PSU");
        }

        return Assert.Single(FindingReview.Review(EventAnalyzer.Analyze(events), events, resolutions));
    }

    private static DiagnosticEvent Test(int day, HardwareTestResult result) =>
        new("Microsoft-Windows-MemoryDiagnostics-Results", "System", 1102, Start.AddDays(day), EventSeverity.Error, EventKind.HardwareTest)
        {
            Subject = result.TestName,
            Test = result,
        };

    private static DiagnosticEvent Restart(DateTimeOffset time, BugCheck? bugCheck) =>
        new("Microsoft-Windows-Kernel-Power", "System", 41, time, EventSeverity.Critical, EventKind.UnexpectedShutdown) { BugCheck = bugCheck };
}
