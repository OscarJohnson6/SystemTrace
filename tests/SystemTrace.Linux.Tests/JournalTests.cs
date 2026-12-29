using System.Globalization;
using SystemTrace.Core.Models;
using SystemTrace.Linux.Events;

namespace SystemTrace.Linux.Tests;

public class JournalTests
{
    private const string BootA = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string BootB = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void ARecordIsReadWithItsTimeNumberAndFields()
    {
        // Shape captured from journalctl 257.
        var record = JournalRecord.Parse($$"""{"__CURSOR":"s=d1a9;i=1a;b={{BootA}};m=f4240;t=663b;x=bb5d","_BOOT_ID":"{{BootA}}","__REALTIME_TIMESTAMP":"1798512055000000","MESSAGE":"Linux version x","PRIORITY":"6"}""");

        Assert.NotNull(record);
        Assert.Equal(0x1a, record.Sequence);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1798512055), record.Time);
        Assert.Equal("Linux version x", record.Message);
    }

    [Theory]
    [InlineData("[72,105]", "Hi")] // Text that isn't valid UTF-8 comes as bytes.
    [InlineData("""["first","second"]""", "first")]
    [InlineData("null", "")] // Too long to print.
    public void AMessageThatIsNotPlainTextIsStillRead(string json, string expected) =>
        Assert.Equal(expected, JournalRecord.Parse($$"""{"__CURSOR":"i=1","_BOOT_ID":"x","__REALTIME_TIMESTAMP":"1","MESSAGE":{{json}}}""")!.Message);

    [Theory]
    [InlineData("")]
    [InlineData("""{"__CURSOR":"i=1","_BOOT_ID":"x","__REALTIME_TIM""")]
    [InlineData("""{"__CURSOR":"i=1","_BOOT_ID":"x"}""")]
    [InlineData("""{"__CURSOR":"none","_BOOT_ID":"x","__REALTIME_TIMESTAMP":"1"}""")]
    public void HalfARecordIsLeftOut(string line) => Assert.Null(JournalRecord.Parse(line));

    [Theory]
    [InlineData("Out of memory: Killed process 812 (web server) total-vm:812kB, anon-rss:1kB", EventKind.OutOfMemory, "web server")]
    [InlineData("Memory cgroup out of memory: Killed process 9 (tail) total-vm:1kB", EventKind.OutOfMemory, "tail")]
    [InlineData("viewer[77]: segfault at 0 ip 00005581 sp 00007ffd error 4 in viewer[5581+1000]", EventKind.ApplicationCrash, "viewer")]
    [InlineData("traps: viewer[77] general protection fault ip:55 sp:7f error:0", EventKind.ApplicationCrash, "viewer")]
    [InlineData("I/O error, dev sdb, sector 2048 op 0x0:(READ) flags 0x0 phys_seg 1 prio class 2", EventKind.DiskError, "sdb")]
    [InlineData("critical medium error, dev nvme0n1, sector 2048 op 0x0:(READ)", EventKind.DiskError, "nvme0n1")]
    [InlineData("EXT4-fs error (device sda2): ext4_find_entry:1455: inode #2: comm ls: reading directory", EventKind.DiskError, "sda2")]
    [InlineData("mmc0: Card stuck being busy! __mmc_poll_for_busy", EventKind.DiskError, "mmcblk0")]
    [InlineData("mmcblk1: recovery failed!", EventKind.DiskError, "mmcblk1")]
    [InlineData("EXT4-fs (mmcblk0p2): Remounting filesystem read-only", EventKind.DiskError, "mmcblk0p2")]
    [InlineData("BTRFS info (device sda1 state E): forced readonly", EventKind.DiskError, "sda1")]
    [InlineData("hwmon hwmon3: Undervoltage detected!", EventKind.LowPower, null)]
    [InlineData("Under-voltage detected! (0x00050005)", EventKind.LowPower, null)]
    [InlineData("mce: [Hardware Error]: Machine check events logged", EventKind.HardwareError, null)]
    [InlineData("pcieport 0000:00:1c.0: PCIe Bus Error: severity=Corrected, type=Physical Layer", EventKind.HardwareError, "0000:00:1c.0")]
    [InlineData("amdgpu 0000:03:00.0: amdgpu: GPU reset(2) succeeded!", EventKind.DisplayDriverRecovery, null)]
    public void KernelMessagesThatMatterAreRecognized(string message, EventKind kind, string? subject)
    {
        var found = JournalCatalog.Interpret(Kernel(message));

        Assert.NotNull(found);
        Assert.Equal((kind, subject), (found.Kind, found.Subject));
        Assert.Equal(message, found.Message);
    }

    [Theory]
    [InlineData("I/O error, dev loop0, sector 0 op 0x0:(READ)")]
    [InlineData("I/O error, dev sr0, sector 0 op 0x0:(READ)")]
    [InlineData("EXT4-fs (sda2): mounted filesystem with ordered data mode")]
    [InlineData("EXT4-fs (sda2): mounted filesystem 0-0 ro with ordered data mode. Quota mode: none.")]
    [InlineData("EXT4-fs (sda2): re-mounted 0-0 r/w. Quota mode: none.")]
    [InlineData("EXT4-fs (sda2): re-mounted 0-0 ro. Quota mode: none.")]
    [InlineData("mmc0: new ultra high speed SDR104 SDXC card at address 0001")]
    [InlineData("hwmon hwmon3: Voltage normalised")]
    [InlineData("sd 0:0:0:0: [sda] Attached SCSI disk")]
    public void OrdinaryKernelMessagesAreLeftAlone(string message) => Assert.Null(JournalCatalog.Interpret(Kernel(message)));

    [Fact]
    public void AProgramCannotPassForTheKernel()
    {
        var record = Record(Now, BootA, ("_TRANSPORT", "syslog"), ("MESSAGE", "Out of memory: Killed process 1 (x)"));

        Assert.Null(JournalCatalog.Interpret(record));
    }

    [Fact]
    public void AFailedServiceIsNamedWithItsReason()
    {
        var found = JournalCatalog.Interpret(Record(Now, BootA, ("MESSAGE_ID", JournalCatalog.UnitFailed), ("UNIT", "demo.service"), ("UNIT_RESULT", "exit-code"), ("PRIORITY", "4")));

        Assert.Equal((EventKind.ServiceFailure, "demo", "exit-code", EventSeverity.Warning), (found!.Kind, found.Subject, found.Detail, found.Severity));
    }

    [Fact]
    public void ACrashLoggedByTheKernelAndBySystemdCountsOnce()
    {
        var kernel = Record(Now, BootA, ("_TRANSPORT", "kernel"), ("MESSAGE", "viewer[77]: segfault at 0 ip 0"));
        var dump = Record(Now.AddSeconds(2), BootA, ("MESSAGE_ID", JournalCatalog.ProgramCrashed), ("COREDUMP_COMM", "viewer"), ("COREDUMP_PID", "77"), ("COREDUMP_SIGNAL_NAME", "SIGSEGV"));
        var another = Record(Now, BootA, ("_TRANSPORT", "kernel"), ("MESSAGE", "viewer[78]: segfault at 0 ip 0"));

        Assert.Equal("systemd-coredump", Assert.Single(JournalCatalog.Interpret([kernel, dump])).Provider);
        Assert.Equal(2, JournalCatalog.Interpret([another, dump]).Count);
    }

    [Theory]
    [InlineData("  0 {0} Tue 2026-12-01 10:00:00 UTC Tue 2026-12-01 11:30:00 UTC")]
    [InlineData(" 0 {0} Tue 2026-12-01 10:00:00 UTC\u2014Tue 2026-12-01 11:30:00 UTC")] // systemd 252 and older.
    public void StartsAreReadFromBothFormats(string format)
    {
        var line = string.Format(CultureInfo.InvariantCulture, format, BootA);

        var boot = Assert.Single(JournalBoots.Parse($"IDX BOOT ID   FIRST ENTRY   LAST ENTRY\n{line}\n"));

        Assert.Equal((BootA, Now.AddHours(-2), Now.AddMinutes(-30)), (boot.Id, boot.First, boot.Last));
    }

    [Fact]
    public void AStartThatEndsWithoutAShutdownIsReportedWhenTheNextBegins()
    {
        var crash = Assert.Single(JournalBoots.UncleanEnds(TwoStarts, []));

        Assert.Equal((EventKind.UnexpectedShutdown, Now), (crash.Kind, crash.Timestamp));
    }

    [Fact]
    public void AShutdownNearTheEndMakesItClean() =>
        Assert.Empty(JournalBoots.UncleanEnds(TwoStarts, [Record(Now.AddMinutes(-31), BootA, ("UNIT", "umount.target"))]));

    [Fact]
    public void TheLogClosingEarlyInTheStartDoesNotCount() =>
        Assert.Single(JournalBoots.UncleanEnds(TwoStarts, [Record(Now.AddHours(-2), BootA, ("MESSAGE_ID", JournalCatalog.JournalStopped))]));

    [Fact]
    public void AnotherStartsShutdownDoesNotCount() =>
        Assert.Single(JournalBoots.UncleanEnds(TwoStarts, [Record(Now.AddMinutes(-30), BootB, ("UNIT", "umount.target"))]));

    [Theory]
    [InlineData(1, "No journal files were opened due to insufficient permissions.", EventSourceStatus.AccessDenied)]
    [InlineData(0, "Hint: You are currently not seeing messages from other users and the system.", EventSourceStatus.AccessDenied)] // It "succeeds".
    [InlineData(1, "No journal files were found.", EventSourceStatus.NotFound)]
    [InlineData(1, "something else", EventSourceStatus.Failed)]
#pragma warning disable CA1416 // Only text is checked here; nothing Linux-only runs.
    public void AnUnreadableLogIsNeverMistakenForAQuietOne(int exitCode, string errors, EventSourceStatus expected) =>
        Assert.Equal(expected, LinuxEventLogProvider.Problem((exitCode, string.Empty, errors))?.Status);

    [Theory]
    [InlineData("0\n", "core\n", false)] // Raspberry Pi OS.
    [InlineData("1\n", "core\n", true)]
    [InlineData("0\n", "|/usr/lib/systemd/systemd-coredump %P\n", true)]
    [InlineData(null, "core\n", true)] // Not known, so not claimed.
    public void ASystemThatDoesNotLogProgramCrashesIsRecognized(string? exceptionTrace, string corePattern, bool logged) =>
        Assert.Equal(logged, LinuxEventLogProvider.LogsProgramCrashes(exceptionTrace, corePattern));

    [Fact]
    public void AReadableLogIsNoProblem() => Assert.Null(LinuxEventLogProvider.Problem((0, "{}", string.Empty)));
#pragma warning restore CA1416

    // The first ended half an hour before the second began.
    private static readonly JournalBoot[] TwoStarts = [new(BootA, Now.AddHours(-2), Now.AddMinutes(-30)), new(BootB, Now, Now.AddHours(1))];

    private static JournalRecord Kernel(string message) => Record(Now, BootA, ("_TRANSPORT", "kernel"), ("MESSAGE", message));

    private static JournalRecord Record(DateTimeOffset time, string boot, params (string Name, string Value)[] fields) =>
        new(time, boot, 1, fields.ToDictionary(f => f.Name, f => f.Value));
}
