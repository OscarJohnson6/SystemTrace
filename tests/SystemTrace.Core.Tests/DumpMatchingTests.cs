using SystemTrace.Core.Analysis;
using SystemTrace.Core.Models;

namespace SystemTrace.Core.Tests;

public class DumpMatchingTests
{
    private static readonly DateTimeOffset Time = new(2026, 11, 24, 17, 12, 0, TimeSpan.FromHours(-6));

    [Fact]
    public void DumpFileIsMatchedToItsCrashIgnoringCase()
    {
        // The bugcheck report says WINDOWS; the folder lists as Windows.
        var crash = Crash(Time, @"C:\WINDOWS\Minidump\112426-11703-01.dmp");
        var file = new DumpFile(@"C:\Windows\Minidump\112426-11703-01.dmp", 5924570, Time.AddMinutes(-1));

        var entry = Assert.Single(DumpMatching.Match([crash], [file]));

        Assert.True(entry.OnDisk);
        Assert.Same(crash, entry.Crash);
        Assert.Equal("112426-11703-01.dmp", entry.FileName);
    }

    [Fact]
    public void CrashWhoseDumpWasDeletedIsStillListed()
    {
        var entry = Assert.Single(DumpMatching.Match([Crash(Time, @"C:\WINDOWS\Minidump\102526-16062-01.dmp")], []));

        Assert.False(entry.OnDisk);
        Assert.Equal("102526-16062-01.dmp", entry.FileName);
        Assert.Null(entry.SizeBytes);
    }

    [Fact]
    public void DumpWithoutACrashInThePeriodIsListedOnItsOwnAndAllAreNewestFirst()
    {
        var older = new DumpFile(@"C:\Windows\Minidump\a.dmp", 1, Time.AddDays(-40));
        var newer = new DumpFile(@"C:\Windows\Minidump\b.dmp", 1, Time);

        var entries = DumpMatching.Match([], [older, newer]);

        Assert.Equal(["b.dmp", "a.dmp"], entries.Select(e => e.FileName));
        Assert.All(entries, e => Assert.Null(e.Crash));
    }

    [Fact]
    public void DumpsOutsideThePeriodAreLeftOutUnlessACrashInThePeriodNamesThem()
    {
        var old = new DumpFile(@"C:\Windows\Minidump\old.dmp", 1, Time.AddDays(-40));
        var recent = new DumpFile(@"C:\Windows\Minidump\recent.dmp", 1, Time.AddDays(-2));

        // Written just before the period starts, but its crash was logged (at the next boot) inside it.
        var edge = new DumpFile(@"C:\Windows\Minidump\edge.dmp", 1, Time.AddDays(-7).AddMinutes(-5));
        var edgeCrash = Crash(Time.AddDays(-7).AddMinutes(2), @"C:\WINDOWS\Minidump\edge.dmp");

        var entries = DumpMatching.Match([edgeCrash], [old, recent, edge], since: Time.AddDays(-7), until: Time);

        Assert.Equal(["recent.dmp", "edge.dmp"], entries.Select(e => e.FileName));
    }

    private static CrashIncident Crash(DateTimeOffset at, string dumpPath) =>
        new(CrashKind.KernelCrash, at, new BugCheck(0x1A, 0x41792, 0, 0, 0), dumpPath, [], []);
}
