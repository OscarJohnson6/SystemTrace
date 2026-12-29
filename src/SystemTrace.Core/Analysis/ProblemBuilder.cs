using System.Globalization;
using SystemTrace.Core.Models;

namespace SystemTrace.Core.Analysis;

/// <summary>
/// Turns findings into problems a person can act on. Several findings can be one problem: nine crashes of seven kinds are
/// "Windows crashed 9 times", and that they differ is itself a clue. Pure, so it's tested with made-up events.
/// </summary>
public static class ProblemBuilder
{
    /// <summary>How long before a crash a new driver or program is still worth mentioning.</summary>
    public static readonly TimeSpan LeadTime = TimeSpan.FromDays(7);

    private const string SystemLogs = "the system's logs";

    public const string MemorySpeedKey = "hardware:memory-speed";

    /// <param name="changes">Must reach back <see cref="LeadTime"/> before the first crash, or its list is incomplete.</param>
    /// <param name="historyStart">The oldest stored event, to tell "nothing was installed" from "not known".</param>
    public static IReadOnlyList<Problem> FromLogs(
        EventAnalysis analysis, IReadOnlyList<Finding> findings, IReadOnlyList<ChangeGroup> changes, DateTimeOffset? historyStart)
    {
        var byKey = findings.ToDictionary(f => f.Key, StringComparer.Ordinal);
        var problems = new List<Problem>();

        foreach (var test in findings.Where(f => f.Key.StartsWith("test:", StringComparison.Ordinal) && IsOpen(f)))
        {
            var passed = analysis.HardwareTests.FirstOrDefault(e =>
                FindingReview.TestKey(e.Test!.TestName) == test.Key && e.Test is { Outcome: TestOutcome.Passed, FoundErrors: false } && e.Timestamp > test.LastSeen);
            problems.Add(new Problem(
                test.Key,
                test.Title,
                ProblemUrgency.LookFirst,
                $"A hardware test on {Day(test.LastSeen)} found errors. That is the hardware reporting its own fault, not a guess from crashes."
                    + (passed is null ? string.Empty : $" A later test on {Day(passed.Timestamp)} found none. If you changed something in between, mark this as fixed."),
                "Yes. Faulty memory can crash Windows and silently damage files.",
                ["Back up anything important.", "Undo memory settings such as XMP, DOCP or EXPO in the BIOS and test again.", "If it still finds errors, test one memory stick at a time to find the bad one."],
                SystemLogs,
                [test.Key]) { CameBack = CameBack([test]) });
        }

        var open = analysis.Crashes.Where(c => !IsSettled(c, byKey)).ToList();
        foreach (var kind in new[] { CrashKind.KernelCrash, CrashKind.UnexplainedShutdown, CrashKind.ForcedPowerOff })
        {
            var crashes = open.Where(c => c.Kind == kind).OrderByDescending(c => c.DetectedAt).ToList();
            if (crashes.Count > 0)
            {
                problems.Add(CrashProblem(kind, crashes, byKey, changes, historyStart));
            }
        }

        var hardware = findings.Where(f => f.Key.StartsWith($"event:{EventKind.HardwareError}|", StringComparison.Ordinal) && IsOpen(f)).ToList();
        if (hardware.Count > 0)
        {
            problems.Add(HardwareErrors(hardware, analysis.EventGroups));
        }

        // Each drive on its own: one can be failing while the others are fine.
        var drives = OpenOf(findings, EventKind.DiskError);
        problems.AddRange(drives.Select(f => DriveErrors(f, analysis.EventGroups)));
        var memory = OpenOf(findings, EventKind.OutOfMemory);
        if (memory.Count > 0)
        {
            problems.Add(OutOfMemory(memory, analysis.EventGroups));
        }

        var power = OpenOf(findings, EventKind.LowPower);
        if (power.Count > 0)
        {
            problems.Add(new Problem(
                "events:power",
                $"The power supply couldn't keep up {Times(Count(power))}",
                ProblemUrgency.LookFirst,
                "The voltage dropped below what the board needs.",
                "Yes. It slows the board down, and can cause crashes and damaged files.",
                ["Use the power supply made for the board, with its own cable.", "Give drives and other USB devices their own power, for example with a powered hub."],
                SystemLogs,
                power.Select(f => f.Key).ToList()) { CameBack = CameBack(power) });
        }

        var explained = drives.Concat(memory).Concat(power).Concat(hardware).ToHashSet();

        // Anything else the user fixed that happened again. Repeated errors nobody acted on stay in the dashboard's list.
        foreach (var finding in findings.Where(f => f.State == FindingState.Recurred && f.Key.StartsWith("event:", StringComparison.Ordinal) && !explained.Contains(f)))
        {
            var group = analysis.EventGroups.FirstOrDefault(g => FindingReview.EventKey(g.Kind, g.Provider, g.EventId, g.Subject) == finding.Key);
            problems.Add(new Problem(
                finding.Key,
                group is null ? finding.Title : PlainText.Event(group.Kind, group.EventId, group.Subject),
                ProblemUrgency.WorthChecking,
                "You marked this as fixed, but it has happened again.",
                "It means the fix didn't work, or only worked for a while.",
                ["Look at the exact message under Repeated errors on the dashboard.", "If it doesn't bother you, choose Ignore it."],
                SystemLogs,
                [finding.Key]) { CameBack = CameBack([finding]) });
        }

        return problems;
    }

    /// <summary>Memory running clearly below the speed the firmware reports for it; null when it isn't, or can't be told.</summary>
    public static Problem? MemorySpeed(ConfigurationSnapshot hardware, IReadOnlyDictionary<string, FindingResolution> resolutions)
    {
        var slow = hardware.MemoryModules
            .Where(m => m is { ConfiguredSpeedMts: > 0, SmbiosSpeedMts: > 0 } && m.ConfiguredSpeedMts < m.SmbiosSpeedMts * 0.9)
            .ToList();
        if (slow.Count == 0 || resolutions.ContainsKey(MemorySpeedKey))
        {
            return null;
        }

        return new Problem(
            MemorySpeedKey,
            "Your memory could run faster",
            ProblemUrgency.WhenYouHaveTime,
            $"Your memory runs at {slow[0].ConfiguredSpeedMts} MT/s, but reports that it can do {slow[0].SmbiosSpeedMts}. Some PCs report this wrongly, and some can't run it faster.",
            "Not urgent. Games and heavy programs may run a little slower.",
            ["Look for a setting called XMP, DOCP or EXPO in the PC's BIOS.", "If the PC becomes unstable afterwards, turn it off again."],
            "this PC's hardware information",
            [MemorySpeedKey]) { CanMarkFixed = false };
    }

    /// <summary>The user dealt with this crash's finding: ignored it, or marked it fixed after this crash happened.</summary>
    public static bool IsSettled(CrashIncident crash, IReadOnlyDictionary<string, Finding> findings) =>
        findings.GetValueOrDefault(FindingReview.KeyFor(crash))?.Resolution is { } r
        && (r.Kind == ResolutionKind.Ignored || crash.DetectedAt <= r.ResolvedAt);

    /// <summary>"Dec 9": short enough for a sentence or a table column.</summary>
    public static string Day(DateTimeOffset time) => time.ToLocalTime().ToString("MMM d", CultureInfo.InvariantCulture);

    private static bool IsOpen(Finding f) => f.State is FindingState.Active or FindingState.Recurred;

    private static Problem CrashProblem(
        CrashKind kind, List<CrashIncident> crashes, Dictionary<string, Finding> findings, IReadOnlyList<ChangeGroup> changes, DateTimeOffset? historyStart)
    {
        var rows = crashes.Select(c => new CrashRow(
            c.DetectedAt,
            PlainText.Crash(c),
            c.BugCheck is { } b ? string.Create(CultureInfo.InvariantCulture, $"0x{b.Code:X} {b.Name}").TrimEnd() : null,
            FindingReview.KeyFor(c),
            Before(c.DetectedAt, changes).Select(x => $"{Name(x)} ({Day(x.FirstSeen)})").ToList(),
            historyStart is { } start && c.DetectedAt - LeadTime >= start) { Incident = c }).ToList();
        var keys = rows.Select(r => r.Key).Distinct(StringComparer.Ordinal).ToList();
        var n = crashes.Count;
        var times = n == 1 ? "once" : $"{n} times";

        var problem = kind switch
        {
            CrashKind.KernelCrash => KernelCrashes(crashes, keys, times, changes),
            CrashKind.UnexplainedShutdown => new Problem(
                "crashes:shutdown",
                $"The PC went off unexpectedly {times}",
                n > 1 ? ProblemUrgency.LookFirst : ProblemUrgency.WorthChecking,
                "It went off without shutting down, and the logs give no reason. That can be a power cut, a power supply problem, overheating or a complete freeze; the logs can't tell which.",
                "If you know why, such as a power cut, no. Otherwise yes: you can lose unsaved work.",
                ["Check that the power cable and its connections are firmly in.", "Record while using the PC. If it goes off again, SystemTrace shows what it was doing just before.", "If it happens mostly in games, the power supply or the cooling is worth checking."],
                SystemLogs,
                keys),
            _ => new Problem(
                "crashes:forced",
                $"The PC was turned off with the power button {times}",
                ProblemUrgency.WorthChecking,
                "Someone held the power button until it went off. That usually means it had frozen, but the logs can't confirm it.",
                "If it froze, yes. If you did it for another reason, you can ignore this.",
                ["Record while using the PC. If it freezes again, SystemTrace shows what it was doing just before.", "Next time it freezes, wait a minute first: a graphics driver can sometimes recover."],
                SystemLogs,
                keys),
        };

        return problem with { Crashes = rows, CameBack = CameBack(keys.Select(k => findings.GetValueOrDefault(k)).OfType<Finding>()) };
    }

    private static Problem KernelCrashes(List<CrashIncident> crashes, List<string> keys, string times, IReadOnlyList<ChangeGroup> changes)
    {
        const string Matters = "Yes. You can lose unsaved work, and it can happen again.";
        if (keys.Count > 1)
        {
            return new Problem(
                "crashes:kernel",
                $"Windows crashed {times}, in {keys.Count} different ways",
                ProblemUrgency.LookFirst,
                "The crashes don't point at one cause. When they differ like this, a hardware problem such as faulty memory becomes more likely, but this isn't proof.",
                Matters,
                ["Search Start for \"Windows Memory Diagnostic\" and run it.", "If you changed memory or BIOS settings recently, undo that first.", "If the test finds errors, test one memory stick at a time."],
                SystemLogs,
                keys);
        }

        var first = crashes.MinBy(c => c.DetectedAt)!;
        var lead = Before(first.DetectedAt, changes)
            .FirstOrDefault(c => c.Type is ChangeType.DriverUpdate or ChangeType.DriverInstalled or ChangeType.WindowsUpdate);
        var seen = crashes.Count == 1
            ? $"{PlainText.Crash(first)}."
            : $"All {crashes.Count} crashes were the same kind, so they probably share one cause. {PlainText.Crash(first)}.";
        if (lead is not null)
        {
            var days = (first.DetectedAt.ToLocalTime().Date - lead.FirstSeen.ToLocalTime().Date).Days;
            var when = days switch { 0 => "the same day as", 1 => "1 day after", _ => $"{days} days after" };
            seen += $" {(crashes.Count == 1 ? "It" : "The first")} came {when} {Name(lead)} was installed. That timing is a clue, not proof.";
        }

        string[] steps = first.BugCheck?.Code switch
        {
            0x116 or 0x117 => ["Install the newest graphics driver from the card maker's website.", "If it began after a driver update, go back to the earlier version."],
            0x124 => ["Undo any overclocking, including XMP, DOCP or EXPO in the BIOS.", "Check that the PC isn't overheating."],
            0x1A or 0x50 or 0x139 => ["Search Start for \"Windows Memory Diagnostic\" and run it.", "If you changed memory or BIOS settings recently, undo that."],
            0xEF => ["Open Terminal as administrator and run: sfc /scannow", "Back up anything important, in case the drive is failing."],
            _ => ["Update your drivers, starting with the graphics driver.", "If something new was installed just before, remove it or go back to its earlier version."],
        };
        return new Problem(
            "crashes:kernel",
            crashes.Count == 1 ? "Windows crashed once" : $"Windows crashed {times}, the same way each time",
            ProblemUrgency.LookFirst,
            seen,
            Matters,
            steps,
            SystemLogs,
            keys);
    }

    private static Problem HardwareErrors(List<Finding> findings, IReadOnlyList<EventGroup> groups)
    {
        var count = findings.Sum(f => f.State == FindingState.Recurred ? f.CountSinceResolved : f.Count);
        var keys = findings.Select(f => f.Key).ToHashSet(StringComparer.Ordinal);
        var matching = groups.Where(g => keys.Contains(FindingReview.EventKey(g.Kind, g.Provider, g.EventId, g.Subject))).ToList();
        var from = matching.Select(g => g.Subject).OfType<string>().Select(PlainText.Device).Distinct(StringComparer.Ordinal).ToList();

        // Without event numbers (Linux) it isn't known here, so it isn't said. Windows logs WHEA 17 and 19 for errors it could correct, 18 for ones it couldn't.
        var unknown = matching.Count == 0 || matching.All(g => g.EventId == 0);
        var corrected = matching.Count > 0 && matching.All(g => g.EventId is 17 or 19);
        return new Problem(
            "events:hardware",
            string.Create(CultureInfo.InvariantCulture, $"Your hardware reported {count:N0} error{(count == 1 ? string.Empty : "s")}"),
            corrected || unknown ? ProblemUrgency.WorthChecking : ProblemUrgency.LookFirst,
            (from.Count == 0 ? "The logs don't name the part." : $"They came from {string.Join(", ", from.Take(3))}{(from.Count > 3 ? $" and {from.Count - 3} more" : string.Empty)}.")
                + (corrected ? " Windows corrected each of them." : unknown ? string.Empty : " At least one couldn't be corrected."),
            corrected || unknown ? "A few are usually harmless. Many in a short time can mean a loose card, a bad slot or a power-saving setting that doesn't work well." : "Yes. Errors that can't be corrected can crash the PC.",
            ["Update the BIOS and the driver of the part named.", "Turn the PC off and reseat the card or drive.", "If they keep coming without other trouble, choose Ignore it."],
            SystemLogs,
            findings.Select(f => f.Key).ToList()) { CameBack = CameBack(findings) };
    }

    private static List<Finding> OpenOf(IReadOnlyList<Finding> findings, EventKind kind) =>
        findings.Where(f => f.Key.StartsWith($"event:{kind}|", StringComparison.Ordinal) && IsOpen(f)).ToList();

    private static int Count(IEnumerable<Finding> findings) => findings.Sum(f => f.State == FindingState.Recurred ? f.CountSinceResolved : f.Count);

    private static string? SubjectOf(Finding finding, IReadOnlyList<EventGroup> groups) =>
        groups.FirstOrDefault(g => FindingReview.EventKey(g.Kind, g.Provider, g.EventId, g.Subject) == finding.Key)?.Subject;

    private static Problem DriveErrors(Finding finding, IReadOnlyList<EventGroup> groups)
    {
        var count = Count([finding]);
        return new Problem(
            finding.Key,
            string.Create(CultureInfo.InvariantCulture, $"The drive {SubjectOf(finding, groups) ?? "(unnamed)"} had {count:N0} error{(count == 1 ? string.Empty : "s")}"),
            ProblemUrgency.LookFirst,
            "The system couldn't read or write part of it, or found its file system damaged. The drive, its cable or its power can be the cause, and so can unplugging it while in use.",
            "Yes. A failing drive can lose your files.",
            ["Back up anything important first.", "Check the cable, or try another port.", "If it keeps happening, check the drive with a tool such as smartctl."],
            SystemLogs,
            [finding.Key]) { CameBack = CameBack([finding]) };
    }

    private static Problem OutOfMemory(List<Finding> findings, IReadOnlyList<EventGroup> groups)
    {
        var names = findings.Select(f => SubjectOf(f, groups)).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        var ended = names.Count == 0 ? "a program" : string.Join(", ", names.Take(3)) + (names.Count > 3 ? $" and {names.Count - 3} more" : string.Empty);
        return new Problem(
            "events:memory",
            $"Memory ran out {Times(Count(findings))}",
            ProblemUrgency.LookFirst,
            $"The system ended {ended} to free memory. A program that is ended isn't always the one that used too much.",
            "Yes. A program ended like this can't save its work.",
            ["Record while it happens to see which program's memory grows.", "Close programs you don't need, or give a service that keeps growing a limit.", "If ordinary use fills the memory, the PC needs more of it, or more swap."],
            SystemLogs,
            findings.Select(f => f.Key).ToList()) { CameBack = CameBack(findings) };
    }

    private static string? CameBack(IEnumerable<Finding> findings)
    {
        var back = findings.Where(f => f.State == FindingState.Recurred).ToList();
        return back.Count == 0
            ? null
            : $"You marked this as fixed on {Day(back.Max(f => f.Resolution!.ResolvedAt))}, but it has happened {Times(back.Sum(f => f.CountSinceResolved))} since.";
    }

    private static string Times(int n) => n == 1 ? "once" : string.Create(CultureInfo.InvariantCulture, $"{n:N0} times");

    // Real first appearances only: a driver that registers itself every time its program starts isn't new each time.
    private static IEnumerable<ChangeGroup> Before(DateTimeOffset crash, IReadOnlyList<ChangeGroup> changes) =>
        changes
            .Where(c => !c.Minor && !c.AtLogStart && c.Type != ChangeType.ProgramRemoved && c.FirstSeen <= crash && c.FirstSeen >= crash - LeadTime)
            .OrderByDescending(c => c.FirstSeen);

    private static string Name(ChangeGroup c) =>
        c.Version is null || c.Name.Contains(c.Version, StringComparison.Ordinal) ? c.Name : $"{c.Name} {c.Version}";
}
