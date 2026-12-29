using SystemTrace.Core.Analysis;
using SystemTrace.Core.Models;

namespace SystemTrace.Core.Tests;

public class ProblemBuilderTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
    private static readonly Dictionary<string, FindingResolution> None = [];

    [Fact]
    public void CrashesOfOneKindAreOneProblemThatNamesWhatWasInstalledBefore()
    {
        var events = new[]
        {
            Change(Now.AddDays(-20), "Older tool"),
            Change(Now.AddDays(-9), "Example driver"),
            Crash(Now.AddDays(-7), 0x133, 1), Crash(Now.AddDays(-4), 0x133, 1), Crash(Now.AddDays(-1), 0x133, 1),
        };

        var problem = Assert.Single(Build(events, None));

        Assert.Equal("Windows crashed 3 times, the same way each time", problem.Title);
        Assert.Contains("2 days after Example driver was installed", problem.Seen, StringComparison.Ordinal);
        Assert.Contains("not proof", problem.Seen, StringComparison.Ordinal);
        Assert.Equal([Now.AddDays(-1), Now.AddDays(-4), Now.AddDays(-7)], problem.Crashes.Select(c => c.At));
        Assert.Contains("Example driver", Assert.Single(problem.Crashes[2].InstalledBefore), StringComparison.Ordinal);
        Assert.Empty(problem.Crashes[0].InstalledBefore);
        Assert.Equal("0x133 DPC_WATCHDOG_VIOLATION", problem.Crashes[0].Code);
    }

    [Fact]
    public void DifferentCrashesAreStillOneProblemAndSuggestTestingMemory()
    {
        uint[] codes = [0x1A, 0x50, 0xD1, 0x7E, 0x3B, 0x139, 0xEF, 0x1A, 0x50];
        var problem = Assert.Single(Build(codes.Select((c, i) => Crash(Now.AddDays(-i - 1), c, 0)), None));

        Assert.Equal("Windows crashed 9 times, in 7 different ways", problem.Title);
        Assert.Equal(7, problem.Keys.Count);
        Assert.Equal(9, problem.Crashes.Count);
        Assert.Contains(problem.Try, t => t.Contains("Memory Diagnostic", StringComparison.Ordinal));
    }

    [Fact]
    public void FixedCrashesDisappearAndNewOnesSayItCameBack()
    {
        var old = Crash(Now.AddDays(-5), 0x133, 1);
        var key = "crash:0x133/0x1";
        var resolved = new Dictionary<string, FindingResolution> { [key] = new(key, Now.AddDays(-3), null) };

        Assert.Empty(Build([old], resolved));

        var back = Assert.Single(Build([old, Crash(Now.AddDays(-1), 0x133, 1)], resolved));
        Assert.Single(back.Crashes);
        Assert.Contains("happened once since", back.CameBack, StringComparison.Ordinal);

        resolved[key] = resolved[key] with { Kind = ResolutionKind.Ignored };
        Assert.Empty(Build([old, Crash(Now.AddDays(-1), 0x133, 1)], resolved));
    }

    [Fact]
    public void AFailedHardwareTestMentionsALaterPass()
    {
        DiagnosticEvent Test(DateTimeOffset at, TestOutcome outcome) =>
            new("Microsoft-Windows-MemoryDiagnostics-Results", "System", 1101, at, EventSeverity.Information, EventKind.HardwareTest) { Test = new HardwareTestResult("Memory test", outcome, null, "") };

        var failed = Test(Now.AddDays(-3), TestOutcome.Failed);

        Assert.DoesNotContain("later test", Assert.Single(Build([failed], None)).Seen, StringComparison.Ordinal);
        Assert.Contains("later test on Dec 19 found none", Assert.Single(Build([failed, Test(Now.AddDays(-1), TestOutcome.Passed)], None)).Seen, StringComparison.Ordinal);
        Assert.Empty(Build([Test(Now, TestOutcome.Passed)], None));
    }

    [Fact]
    public void AnUnknownStopCodeIsNotExplainedAndAShortHistoryIsAdmitted()
    {
        var crash = Assert.Single(Assert.Single(Build([Crash(Now, 0xABCD, 0)], None)).Crashes);

        Assert.Contains("no plain explanation", crash.What, StringComparison.Ordinal);
        Assert.False(crash.WeekCovered);
    }

    [Fact]
    public void OrdinaryRepeatedErrorsAreNotProblems()
    {
        var events = Enumerable.Range(1, 5).Select(i => new DiagnosticEvent("Application Error", "Application", 1000, Now.AddDays(-i), EventSeverity.Error, EventKind.ApplicationCrash) { Subject = "tool.exe" });

        Assert.Empty(Build(events, None));
    }

    [Theory]
    [InlineData(@"PCI\VEN_8086&DEV_1234&SUBSYS_00000000&REV_01", "an Intel device (8086:1234)")]
    [InlineData(@"PCI\VEN_FFFF&DEV_1234", "a PCI device (FFFF:1234)")]
    [InlineData("Example port", "Example port")]
    public void DeviceNumbersBecomeAMakerOnlyWhenItIsKnown(string logged, string expected) => Assert.Equal(expected, PlainText.Device(logged));

    [Theory]
    [InlineData(ChangeType.DriverUpdate, "NVIDIA - Display", "Runs the graphics card")]
    [InlineData(ChangeType.WindowsUpdate, "2026-11 Security Update (KB5132061)", "Monthly update")]
    [InlineData(ChangeType.WindowsUpdate, "Microsoft Defender security intelligence", "New virus descriptions")]
    [InlineData(ChangeType.DriverInstalled, "BEDaisy", "Anti-cheat")]
    [InlineData(ChangeType.ProgramInstalled, "Example program", null)] // Unknown stays blank instead of a guess.
    public void InstalledThingsAreExplainedOnlyWhenKnown(ChangeType type, string name, string? expected)
    {
        var text = PlainText.Change(type, name);
        Assert.True(expected is null ? text is null : text?.StartsWith(expected, StringComparison.Ordinal), $"{name}: {text}");
    }

    [Fact]
    public void CrashCountsArePluralizedProperly() =>
        Assert.Equal(["1 kernel crash", "2 kernel crashes", "2 forced power-offs"],
            [CrashKindText.Count(CrashKind.KernelCrash, 1), CrashKindText.Count(CrashKind.KernelCrash, 2), CrashKindText.Count(CrashKind.ForcedPowerOff, 2)]);

    [Theory]
    [InlineData(17, ProblemUrgency.WorthChecking)]
    [InlineData(18, ProblemUrgency.LookFirst)]
    public void UncorrectedHardwareErrorsAreMoreUrgent(int eventId, ProblemUrgency expected)
    {
        var error = new DiagnosticEvent("Microsoft-Windows-WHEA-Logger", "System", eventId, Now, EventSeverity.Warning, EventKind.HardwareError) { Subject = "Example port" };

        var problem = Assert.Single(Build([error], None));

        Assert.Equal(expected, problem.Urgency);
        Assert.Contains("Example port", problem.Seen, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(2133u, 3600u, true)]
    [InlineData(3600u, 3600u, false)]
    [InlineData(null, 3600u, false)]
    public void MemorySpeedIsMentionedOnlyWhenBothSpeedsAreKnownAndDiffer(uint? running, uint? reported, bool expected)
    {
        var hardware = new ConfigurationSnapshot(
            new SystemInfo("PC", null, new OperatingSystemInfo("Windows", "Windows 11", null, "10.0", "X64"), new CpuInfo("CPU", 8), new MemoryInfo(1), Now),
            null,
            [new MemoryModule("A1", "DDR4", 1, reported, running, null, null, null)],
            []);

        Assert.Equal(expected, ProblemBuilder.MemorySpeed(hardware, None) is not null);
    }

    [Fact]
    public void EachFailingDriveIsItsOwnProblem()
    {
        var problems = Build([Linux(EventKind.DiskError, "sda", 1), Linux(EventKind.DiskError, "sda", 2), Linux(EventKind.DiskError, "sdb", 1)], []);

        Assert.Equal(["The drive sda had 2 errors", "The drive sdb had 1 error"], problems.Select(p => p.Title).Order());
    }

    [Fact]
    public void AFailingCardItsPartitionAndTheShutdownAfterItAreOneProblem()
    {
        var problem = Assert.Single(Build(FailingCard(), []));

        Assert.Equal("The drive mmcblk0 had 4 errors", problem.Title);
        Assert.Contains("it stopped responding", problem.Seen, StringComparison.Ordinal);
        Assert.Contains("read-only", problem.Seen, StringComparison.Ordinal);
        Assert.Contains("went off without shutting down once", problem.Seen, StringComparison.Ordinal);
        Assert.Contains("isn't proof", problem.Seen, StringComparison.Ordinal);
        Assert.Single(problem.Crashes);
        Assert.DoesNotContain(problem.Try, t => t.Contains("cable", StringComparison.Ordinal) || t.Contains("smartctl", StringComparison.Ordinal));
        Assert.DoesNotContain(problem.Keys, k => k.StartsWith("crash:", StringComparison.Ordinal)); // Ignoring the drive must not hide every later shutdown.
    }

    [Fact]
    public void FixingTheDriveSettlesTheShutdownItCameWithButNotALaterOne()
    {
        var card = FailingCard();
        var answers = card.Where(e => e.Kind == EventKind.DiskError).Select(e => FindingReview.EventKey(e.Kind, e.Provider, 0, e.Subject)).Distinct()
            .ToDictionary(k => k, k => new FindingResolution(k, Now.AddDays(-4), null));

        Assert.Empty(Build(card, answers));
        Assert.Equal("The PC went off unexpectedly once", Assert.Single(Build([.. card, Off(Now.AddDays(-4).AddHours(5))], answers)).Title);
    }

    [Fact]
    public void AnIgnoredDriveExplainsNoShutdown()
    {
        var card = FailingCard();
        var answers = card.Where(e => e.Kind == EventKind.DiskError).Select(e => FindingReview.EventKey(e.Kind, e.Provider, 0, e.Subject)).Distinct()
            .ToDictionary(k => k, k => new FindingResolution(k, Now, null) { Kind = ResolutionKind.Ignored });

        Assert.StartsWith("The PC went off", Assert.Single(Build(card, answers)).Title, StringComparison.Ordinal);
    }

    [Fact]
    public void AShutdownLongAfterDriveErrorsIsItsOwnProblem() =>
        Assert.Equal(2, Build([Linux(EventKind.DiskError, "sda", 5), Off(Now.AddDays(-2))], []).Count);

    [Theory]
    [InlineData("mmcblk0p2", "mmcblk0")]
    [InlineData("mmcblk0", "mmcblk0")]
    [InlineData("nvme0n1p3", "nvme0n1")]
    [InlineData("nvme0n1", "nvme0n1")]
    [InlineData("sda1", "sda")]
    [InlineData("dm-0", "dm-0")]
    [InlineData(null, "(unnamed)")]
    public void APartitionBelongsToItsDrive(string? subject, string drive) => Assert.Equal(drive, ProblemBuilder.DriveOf(subject));

    // Two errors, a restart without a shutdown, then no answer and read-only.
    private static List<DiagnosticEvent> FailingCard() =>
    [
        Linux(EventKind.DiskError, "mmcblk0", 5),
        Linux(EventKind.DiskError, "mmcblk0p2", 5),
        Off(Now.AddDays(-5).AddHours(2)),
        Linux(EventKind.DiskError, "mmcblk0", 5) with { Timestamp = Now.AddDays(-5).AddHours(3), Detail = DriveErrorDetail.NotResponding },
        Linux(EventKind.DiskError, "mmcblk0p2", 5) with { Timestamp = Now.AddDays(-5).AddHours(3), Detail = DriveErrorDetail.ReadOnly },
    ];

    private static DiagnosticEvent Off(DateTimeOffset at) => new("systemd", "System", 0, at, EventSeverity.Critical, EventKind.UnexpectedShutdown);

    [Fact]
    public void RunningOutOfMemoryNamesWhatWasEndedAsOneProblem()
    {
        var problem = Assert.Single(Build([Linux(EventKind.OutOfMemory, "web", 1), Linux(EventKind.OutOfMemory, "db", 2)], []));

        Assert.Equal("Memory ran out 2 times", problem.Title);
        Assert.Contains("web", problem.Seen, StringComparison.Ordinal);
        Assert.Contains("db", problem.Seen, StringComparison.Ordinal);
    }

    [Fact]
    public void AMarkedDriveThatFailsAgainIsListedOnce()
    {
        var key = FindingReview.EventKey(EventKind.DiskError, "kernel", 0, "sda");
        var problem = Assert.Single(Build([Linux(EventKind.DiskError, "sda", 1), Linux(EventKind.DiskError, "sda", 9)], new() { [key] = new(key, Now.AddDays(-5), null) }));

        Assert.Equal("The drive sda had 1 error", problem.Title);
        Assert.NotNull(problem.CameBack);
    }

    [Fact]
    public void ALogWithoutEventNumbersDoesNotClaimAnErrorCouldNotBeCorrected()
    {
        var problem = Assert.Single(Build([Linux(EventKind.HardwareError, "0000:00:1c.0", 1)], []));

        Assert.DoesNotContain("corrected", problem.Seen, StringComparison.Ordinal);
        Assert.Equal(ProblemUrgency.WorthChecking, problem.Urgency);
    }

    private static DiagnosticEvent Linux(EventKind kind, string subject, int daysAgo) =>
        new("kernel", "System", 0, Now.AddDays(-daysAgo), EventSeverity.Error, kind) { Subject = subject };

    private static IReadOnlyList<Problem> Build(IEnumerable<DiagnosticEvent> source, Dictionary<string, FindingResolution> resolutions)
    {
        var events = source.OrderBy(e => e.Timestamp).ToList();
        var analysis = EventAnalyzer.Analyze(events);
        return ProblemBuilder.FromLogs(
            analysis, FindingReview.Review(analysis, events, resolutions), ChangeTimeline.Build(events, null, null), events.Min(e => e.Timestamp));
    }

    private static DiagnosticEvent Crash(DateTimeOffset at, uint code, ulong first) =>
        new("Microsoft-Windows-WER-SystemErrorReporting", "System", 1001, at, EventSeverity.Error, EventKind.BugCheckReport) { BugCheck = new BugCheck(code, first, 0, 0, 0) };

    private static DiagnosticEvent Change(DateTimeOffset at, string name) =>
        new("Service Control Manager", "System", 7045, at, EventSeverity.Information, EventKind.SystemChange)
        {
            Subject = name,
            Change = new SystemChange(ChangeType.DriverInstalled, name, null, Minor: false),
        };
}
