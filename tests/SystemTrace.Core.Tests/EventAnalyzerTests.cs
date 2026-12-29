using SystemTrace.Core.Analysis;
using SystemTrace.Core.Models;

namespace SystemTrace.Core.Tests;

public class EventAnalyzerTests
{
    private static readonly DateTimeOffset Boot = new(2026, 11, 24, 17, 12, 0, TimeSpan.FromHours(-6));
    private static readonly BugCheck MemoryManagement = new(0x1A, 0x41792, 0xFFFF83811116D1D0, 0x1000000000, 0);

    [Fact]
    public void AllRecordsFromOneRestartFormOneIncident()
    {
        var analysis = EventAnalyzer.Analyze(Restart(Boot, MemoryManagement, dumpWritten: true));

        var crash = Assert.Single(analysis.Crashes);
        Assert.Equal(CrashKind.KernelCrash, crash.Kind);
        Assert.Equal(MemoryManagement, crash.BugCheck);
        Assert.Equal(@"C:\Windows\Minidump\a.dmp", crash.DumpPath);
        Assert.Equal(4, crash.Evidence.Count);
    }

    [Fact]
    public void RepeatedRestartRecordStartsANewIncidentEvenWhenClose()
    {
        var analysis = EventAnalyzer.Analyze(
        [
            Event(EventKind.UnexpectedShutdown, Boot),
            Event(EventKind.UnexpectedShutdown, Boot.AddMinutes(2)),
        ]);

        Assert.Equal(2, analysis.Crashes.Count);
    }

    [Fact]
    public void SupportingEventsAttachToTheNearestIncident()
    {
        // Two crashes six minutes apart: their windows overlap, but each boot's dump record is its own.
        var first = Restart(Boot, MemoryManagement, dumpWritten: true);
        var second = Restart(Boot.AddMinutes(6), MemoryManagement, dumpWritten: true);

        var analysis = EventAnalyzer.Analyze([.. first, .. second]);

        Assert.Equal(2, analysis.Crashes.Count);
        Assert.All(analysis.Crashes, c => Assert.Single(c.Evidence, e => e.Kind == EventKind.CrashDumpStatus));
    }

    [Fact]
    public void RestartWithoutStopCodeIsUnexplainedNotAssumedToBeACrash()
    {
        var analysis = EventAnalyzer.Analyze([Event(EventKind.UnexpectedShutdown, Boot), Event(EventKind.DirtyShutdown, Boot)]);

        Assert.Equal(CrashKind.UnexplainedShutdown, Assert.Single(analysis.Crashes).Kind);
        Assert.Empty(analysis.CrashSignatures);
    }

    [Fact]
    public void PowerButtonPressMeansForcedPowerOff()
    {
        var analysis = EventAnalyzer.Analyze([Event(EventKind.UnexpectedShutdown, Boot) with { PowerButtonPressed = true }]);

        Assert.Equal(CrashKind.ForcedPowerOff, Assert.Single(analysis.Crashes).Kind);
    }

    [Fact]
    public void FailedDumpWriteIsReportedInsteadOfClaimingADumpExists()
    {
        var crash = Assert.Single(EventAnalyzer.Analyze(Restart(Boot, MemoryManagement, dumpWritten: false)).Crashes);

        Assert.Contains(crash.Notes, n => n.Contains("writing the dump failed", StringComparison.Ordinal));
        Assert.DoesNotContain(crash.Notes, n => n.StartsWith("Windows reported a crash dump", StringComparison.Ordinal));
    }

    [Fact]
    public void CrashesGroupBySignatureIncludingSubtype()
    {
        var days = Enumerable.Range(0, 3).Select(d => Boot.AddDays(-10 * d));
        var events = days.SelectMany(d => Restart(d, MemoryManagement with { Parameter2 = (ulong)d.Day }, dumpWritten: true))
            .Concat(Restart(Boot.AddDays(-40), new BugCheck(0x1A, 0x3F, 0, 0, 0), dumpWritten: true))
            // 0xF7's first parameter is a stack cookie, not a subtype, so differing values still match.
            .Concat(Restart(Boot.AddDays(-50), new BugCheck(0xF7, 1, 0, 0, 0), dumpWritten: true))
            .Concat(Restart(Boot.AddDays(-60), new BugCheck(0xF7, 2, 0, 0, 0), dumpWritten: true));

        var signatures = EventAnalyzer.Analyze(events).CrashSignatures;

        Assert.Equal(["0x1A/0x41792", "0xF7", "0x1A/0x3F"], signatures.Select(s => s.Signature));
        Assert.Equal([3, 2, 1], signatures.Select(s => s.Count));
    }

    [Fact]
    public void HardwareErrorsNearACrashAreEvidenceButDistantOnesAreNot()
    {
        var analysis = EventAnalyzer.Analyze(
        [
            .. Restart(Boot, MemoryManagement, dumpWritten: true),
            Event(EventKind.HardwareError, Boot.AddMinutes(-5)),
            Event(EventKind.HardwareError, Boot.AddHours(-2)),
        ]);

        Assert.Single(Assert.Single(analysis.Crashes).Evidence, e => e.Kind == EventKind.HardwareError);
        Assert.Equal(2, Assert.Single(analysis.EventGroups).Count);
    }

    [Fact]
    public void ShutdownRequestedBeforeTheRestartIsNoted()
    {
        var request = Event(EventKind.RequestedShutdown, Boot.AddMinutes(-3)) with
        {
            Subject = @"C:\WINDOWS\system32\shutdown.exe",
            Detail = "restart: Other (Unplanned)",
        };

        var crash = Assert.Single(EventAnalyzer.Analyze([request, Event(EventKind.UnexpectedShutdown, Boot)]).Crashes);

        Assert.Contains("shutdown.exe requested a shutdown or restart (restart: Other (Unplanned)) 3 minute(s) before", Assert.Single(crash.Notes), StringComparison.Ordinal);
    }

    [Fact]
    public void TheRestartTimeIsWindowsOwnRecordEvenWhenAnotherWasLoggedFirst()
    {
        var request = Event(EventKind.RequestedShutdown, Boot.AddSeconds(30)) with { Subject = "shutdown.exe" };

        var crash = Assert.Single(EventAnalyzer.Analyze([Event(EventKind.DirtyShutdown, Boot), request, Event(EventKind.UnexpectedShutdown, Boot.AddMinutes(1))]).Crashes);

        Assert.Contains("shutdown.exe requested", Assert.Single(crash.Notes), StringComparison.Ordinal);
    }

    [Fact]
    public void ShutdownRequestedAfterBootingAgainIsNotBlamedForTheRestart()
    {
        var laterRequest = Event(EventKind.RequestedShutdown, Boot.AddMinutes(4)) with { Subject = "shutdown.exe" };

        var crash = Assert.Single(EventAnalyzer.Analyze([Event(EventKind.UnexpectedShutdown, Boot), laterRequest]).Crashes);

        Assert.Contains(laterRequest, crash.Evidence);
        Assert.Empty(crash.Notes);
    }

    [Fact]
    public void RecurringEventsGroupBySubject()
    {
        var analysis = EventAnalyzer.Analyze(
        [
            Event(EventKind.ServiceFailure, Boot) with { Subject = "Steam Client Service" },
            Event(EventKind.ServiceFailure, Boot.AddDays(1)) with { Subject = "Steam Client Service" },
            Event(EventKind.ServiceFailure, Boot) with { Subject = "VMSP" },
        ]);

        Assert.Equal([2, 1], analysis.EventGroups.Select(g => g.Count));
        Assert.Equal("Steam Client Service", analysis.EventGroups[0].Subject);
    }

    // What Windows logs for one crash: restart records at boot, then the bugcheck report once WER runs.
    private static DiagnosticEvent[] Restart(DateTimeOffset boot, BugCheck bugCheck, bool dumpWritten) =>
    [
        Event(EventKind.UnexpectedShutdown, boot) with { BugCheck = bugCheck },
        Event(EventKind.DirtyShutdown, boot.AddSeconds(1)),
        Event(EventKind.CrashDumpStatus, boot.AddSeconds(-1)) with { EventId = dumpWritten ? 162 : 161 },
        Event(EventKind.BugCheckReport, boot.AddMinutes(2)) with { BugCheck = bugCheck, FilePath = @"C:\Windows\Minidump\a.dmp" },
    ];

    private static DiagnosticEvent Event(EventKind kind, DateTimeOffset time) =>
        new("Test", "System", 0, time, EventSeverity.Error, kind);
}
