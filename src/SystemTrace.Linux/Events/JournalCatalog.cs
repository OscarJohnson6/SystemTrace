using System.Text.RegularExpressions;
using SystemTrace.Core.Models;

namespace SystemTrace.Linux.Events;

/// <summary>
/// The journal records SystemTrace collects. systemd marks its own with fixed IDs. The kernel only writes text, so its
/// messages are recognized by their wording, from the kernel's source; anything else is left alone rather than guessed.
/// </summary>
internal static partial class JournalCatalog
{
    // https://github.com/systemd/systemd/blob/main/src/systemd/sd-messages.h
    public const string UnitFailed = "d9b373ed55a64feb8242e02dbe79a49c";
    public const string ProgramCrashed = "fc2e22bc6ee647b6b90729ab34a250b1";
    public const string ShutdownStarted = "98268866d1d54a499c4e98921d93bc40";
    public const string JournalStopped = "d93fb3c9c24d451a97cea615ce59c00b";

    /// <summary>Bump when anything here is recognized differently, so the logs are read again in full.</summary>
    public const string Version = "linux-2";

    /// <summary>So journalctl does the filtering. "+" between them means "or".</summary>
    public static IReadOnlyList<string> Matches { get; } = ["_TRANSPORT=kernel", $"MESSAGE_ID={UnitFailed}", $"MESSAGE_ID={ProgramCrashed}"];

    public static IReadOnlyList<string> Fields { get; } =
        ["MESSAGE", "MESSAGE_ID", "PRIORITY", "_TRANSPORT", "UNIT", "USER_UNIT", "UNIT_RESULT", "COREDUMP_COMM", "COREDUMP_PID", "COREDUMP_EXE", "COREDUMP_SIGNAL_NAME"];

    /// <summary>Crash dumps can put a whole call stack in one message.</summary>
    private const int LongestMessage = 2000;

    /// <summary>A crashing program can be logged by the kernel and by systemd: that is one crash.</summary>
    private static readonly TimeSpan SameCrash = TimeSpan.FromMinutes(1);

    public static IReadOnlyList<DiagnosticEvent> Interpret(IEnumerable<JournalRecord> records)
    {
        var all = records.ToList();
        var dumps = all.Where(r => r["MESSAGE_ID"] == ProgramCrashed).ToLookup(r => (r.BootId, r["COREDUMP_PID"]), r => r.Time);
        return all
            .Where(r => !(r.IsKernel && KernelCrash().Match(r.Message) is { Success: true } m
                && dumps[(r.BootId, m.Groups["pid"].Value)].Any(t => (t - r.Time).Duration() <= SameCrash)))
            .Select(Interpret)
            .OfType<DiagnosticEvent>()
            .ToList();
    }

    public static DiagnosticEvent? Interpret(JournalRecord record)
    {
        switch (record["MESSAGE_ID"])
        {
            case UnitFailed when (record["UNIT"] ?? record["USER_UNIT"]) is { } unit:
                return Event(record, "systemd", EventKind.ServiceFailure, unit.EndsWith(".service", StringComparison.Ordinal) ? unit[..^".service".Length] : unit, record["UNIT_RESULT"]);
            case ProgramCrashed when record["COREDUMP_COMM"] is { } program:
                return Event(record, "systemd-coredump", EventKind.ApplicationCrash, program, record["COREDUMP_SIGNAL_NAME"]) with { FilePath = record["COREDUMP_EXE"] };
        }

        if (!record.IsKernel)
        {
            return null;
        }

        foreach (var (pattern, kind, detail) in KernelMessages)
        {
            if (pattern.Match(record.Message) is { Success: true } match)
            {
                // A memory card's slot has a number, and its drive is named after it: the card in mmc0 is mmcblk0.
                var subject = match.Groups["slot"] is { Success: true } slot ? $"mmcblk{slot.Value}"
                    : match.Groups["subject"] is { Success: true } named ? named.Value
                    : null;
                return subject is not null && NotADrive().IsMatch(subject) && kind == EventKind.DiskError
                    ? null
                    : Event(record, "kernel", kind, subject, detail);
            }
        }

        return null;
    }

    private static readonly (Regex Pattern, EventKind Kind, string? Detail)[] KernelMessages =
    [
        (OutOfMemory(), EventKind.OutOfMemory, null),
        (KernelCrash(), EventKind.ApplicationCrash, null),
        (DriveError(), EventKind.DiskError, null),
        (FileSystemError(), EventKind.DiskError, null),
        (CardNotResponding(), EventKind.DiskError, DriveErrorDetail.NotResponding),
        (SwitchedToReadOnly(), EventKind.DiskError, DriveErrorDetail.ReadOnly),
        (LowPower(), EventKind.LowPower, null),
        (MachineCheck(), EventKind.HardwareError, null),
        (PciError(), EventKind.HardwareError, null),
        (GraphicsReset(), EventKind.DisplayDriverRecovery, null),
    ];

    private static DiagnosticEvent Event(JournalRecord record, string provider, EventKind kind, string? subject, string? detail) =>
        new(provider, LogCoverage.CrashLog, 0, record.Time, Severity(record["PRIORITY"]), kind)
        {
            RecordId = record.Sequence,
            Subject = subject,
            Detail = detail,
            Message = record.Message.Length > LongestMessage ? record.Message[..LongestMessage] : record.Message,
        };

    // syslog's levels, 0 (emergency) to 7 (debug).
    private static EventSeverity Severity(string? priority) => priority switch
    {
        "0" or "1" or "2" => EventSeverity.Critical,
        "3" => EventSeverity.Error,
        "4" => EventSeverity.Warning,
        "5" or "6" => EventSeverity.Information,
        "7" => EventSeverity.Verbose,
        _ => EventSeverity.Unknown,
    };

    // "Memory cgroup" when a container's or service's own limit was reached, without it when the whole PC ran out.
    [GeneratedRegex(@"^(Memory cgroup out|Out) of memory: Killed process \d+ \((?<subject>.+?)\)")]
    private static partial Regex OutOfMemory();

    [GeneratedRegex(@"^(traps: )?(?<subject>.+)\[(?<pid>\d+)\]:? (segfault at|general protection|trap )")]
    private static partial Regex KernelCrash();

    [GeneratedRegex(@"^(blk_update_request: )?(I/O|critical medium|critical target) error, dev (?<subject>\S+?),? sector")]
    private static partial Regex DriveError();

    [GeneratedRegex(@"^(EXT4-fs error \(device (?<subject>[^)]+)\)|BTRFS (error|critical) \(device (?<subject>[^)\s]+).*(corrupt|csum failed)|XFS \((?<subject>[^)]+)\): .*[Cc]orruption)")]
    private static partial Regex FileSystemError();

    [GeneratedRegex(@"^mmc(?<slot>\d+): Card stuck being busy!|^mmc(blk)?(?<slot>\d+): recovery failed!")]
    private static partial Regex CardNotResponding();

    // Only when an error caused it. Every start mounts drives read-only first, which is logged as "mounted" or "re-mounted".
    [GeneratedRegex(@"^EXT4-fs \((?<subject>[^)]+)\): Remounting filesystem read-only|^BTRFS \w+ \(device (?<subject>[^)\s]+)[^)]*\): forced readonly")]
    private static partial Regex SwitchedToReadOnly();

    // Loop devices are files, and floppy and optical drives report errors for a missing or scratched disc.
    [GeneratedRegex(@"^(loop|fd|sr)\d")]
    private static partial Regex NotADrive();

    [GeneratedRegex(@"^(hwmon \w+: )?(Undervoltage|Under-voltage) detected")]
    private static partial Regex LowPower();

    [GeneratedRegex(@"^(mce: )?\[Hardware Error\]: Machine check events logged|^EDAC (?<subject>MC\d+): \d+ (CE|UE) ")]
    private static partial Regex MachineCheck();

    [GeneratedRegex(@"^\w+ (?<subject>[0-9a-f]{4}:[0-9a-f]{2}:[0-9a-f]{2}\.\d): (AER: )?PCIe Bus Error: ")]
    private static partial Regex PciError();

    [GeneratedRegex(@"^amdgpu .*GPU reset\(\d+\) succeeded|^i915 .*GPU HANG")]
    private static partial Regex GraphicsReset();
}
