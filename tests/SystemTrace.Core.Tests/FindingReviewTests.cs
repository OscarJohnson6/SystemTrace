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

    private static DiagnosticEvent Restart(DateTimeOffset time, BugCheck? bugCheck) =>
        new("Microsoft-Windows-Kernel-Power", "System", 41, time, EventSeverity.Critical, EventKind.UnexpectedShutdown) { BugCheck = bugCheck };
}
