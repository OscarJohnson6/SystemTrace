using System.Globalization;
using SystemTrace.Core.Models;

namespace SystemTrace.Core.Analysis;

/// <summary>
/// What a recording or a deep scan suggests looking at. Heavy use alone is never a problem, or every game would be one:
/// it becomes a question for the user. The limits are deliberately cautious. Pure, so it's tested with made-up samples.
/// </summary>
public static class UsageFindings
{
    /// <summary>A shorter recording says too little about what's usual.</summary>
    public static readonly TimeSpan MinimumLength = TimeSpan.FromMinutes(1);

    public const double SlowResponseMs = 100;
    public const int MinimumPauses = 10;
    public const double MinimumPauseShare = 0.05;
    public const double HighAverageCpu = 25;
    public const double HighAverageGpu = 50;
    private const int MinimumProcessSamples = 10;

    /// <param name="hardware">Names the drive; null gives its number.</param>
    public static IReadOnlyList<Problem> SlowDrives(RecordingSession session, IReadOnlyList<MetricSample> samples, ConfigurationSnapshot? hardware)
    {
        if (session.Interval * samples.Count < MinimumLength)
        {
            return [];
        }

        return samples
            .SelectMany(s => s.Values.Where(v => v.Key.StartsWith("disk.", StringComparison.Ordinal) && v.Key.EndsWith(".latency_ms", StringComparison.Ordinal)))
            .GroupBy(v => v.Key.Split('.')[1], StringComparer.Ordinal)
            .Select(g => (Disk: g.Key, Total: g.Count(), Slow: g.Count(v => v.Value > SlowResponseMs)))
            .Where(d => d.Slow >= MinimumPauses && d.Slow >= d.Total * MinimumPauseShare)
            .Select(d =>
            {
                var letters = hardware?.Disks.FirstOrDefault(x => x.Number.ToString(CultureInfo.InvariantCulture) == d.Disk)?.DriveLetters ?? [];
                var name = letters.Count > 0 ? $"drive {string.Join(", ", letters)}" : $"disk {d.Disk}";
                var key = $"recording:slow-drive:{d.Disk}";
                return new Problem(
                    key,
                    $"Your {name} kept pausing",
                    ProblemUrgency.WorthChecking,
                    $"In {d.Slow} of {d.Total} readings it took more than 0.1 seconds to answer on average. An SSD normally answers far faster; an older hard disk can pause like this when it's busy or waking up.",
                    "Maybe. Pauses like this can feel like short freezes. One recording isn't enough to say the drive is failing.",
                    ["Back up anything important.", "Record again while the PC feels slow, and once with a laptop plugged in: power saving can cause this too.", "If it keeps pausing, check the drive with its maker's own tool."],
                    FoundIn(session),
                    [key]);
            })
            .ToList();
    }

    public static IReadOnlyList<NormalQuestion> HeavyPrograms(RecordingSession session, IReadOnlyList<ProcessSample> samples)
    {
        if (samples.Count < MinimumProcessSamples || samples[^1].Timestamp - samples[0].Timestamp < MinimumLength)
        {
            return [];
        }

        var questions = new List<NormalQuestion>();
        foreach (var program in ProcessAnalysis.Summarize(samples).Where(p => !p.Name.StartsWith("SystemTrace", StringComparison.OrdinalIgnoreCase)))
        {
            // One question per program: the graphics card says more about what it was doing than the processor.
            var (part, average, peak) = program.AverageGpuPercent >= HighAverageGpu
                ? ("graphics card", program.AverageGpuPercent.Value, program.PeakGpuPercent ?? program.AverageGpuPercent.Value)
                : ("processor", program.AverageCpuPercent, program.PeakCpuPercent);
            if (part == "processor" && average < HighAverageCpu)
            {
                continue;
            }

            var key = $"recording:program:{program.Name.ToUpperInvariant()}";
            questions.Add(new NormalQuestion(
                key,
                string.Create(CultureInfo.InvariantCulture, $"{program.Name} used {average:0}% of your {part}"),
                string.Create(CultureInfo.InvariantCulture, $"That's the average over the recording, with a peak of {peak:0}%.{(part == "graphics card" ? " It's usual for a game." : string.Empty)}"),
                FoundIn(session),
                [key])
            {
                IfNot = part == "graphics card"
                    ? ["If it's a game, lower its graphics settings or limit its frame rate.", "If it isn't, close it and see whether the PC feels better."]
                    : ["Restart it, then update it.", "If it still does this, ask its maker or remove it."],
            });
        }

        return questions.Take(5).ToList();
    }

    /// <param name="differences">Between the newest deep scan and the one before.</param>
    /// <param name="isIgnored">Programs the user already said are normal.</param>
    public static NormalQuestion? NewStartupPrograms(IReadOnlyList<InventoryDifference> differences, DateTimeOffset scannedAt, Func<string, bool> isIgnored)
    {
        var added = differences
            .Where(d => d is { Kind: InventoryChangeKind.Added, Category: InventoryCategory.Startup }
                && d.Item.Setting?.Contains("Disabled", StringComparison.OrdinalIgnoreCase) != true)
            .Select(d => (d.Item.Name, Key: $"scan:startup:{d.Item.Key.ToUpperInvariant()}"))
            .Where(d => !isIgnored(d.Key))
            .DistinctBy(d => d.Key)
            .ToList();
        if (added.Count == 0)
        {
            return null;
        }

        return new NormalQuestion(
            "scan:startup",
            added.Count == 1 ? $"{added[0].Name} now starts with Windows" : $"{added.Count} programs now start with Windows",
            $"Not in the startup list last time: {string.Join(", ", added.Select(a => a.Name))}.",
            $"deep scan, {ProblemBuilder.Day(scannedAt)}, compared with the one before",
            added.Select(a => a.Key).ToList())
        {
            IfNot = ["Open Task Manager and choose Startup apps.", "Turn off what you don't need. The program itself stays installed."],
        };
    }

    /// <summary>The user said "no, that's not normal", so the question becomes a problem.</summary>
    public static Problem AsProblem(NormalQuestion question) => new(
        question.Id,
        question.Title,
        ProblemUrgency.WorthChecking,
        $"{question.Detail} You said this isn't normal for you.",
        "It can make the PC slower, but it doesn't mean something is broken.",
        question.IfNot,
        question.FoundIn,
        question.Keys);

    private static string FoundIn(RecordingSession session) => $"recording {session.Id}, {ProblemBuilder.Day(session.StartedAt)}";
}
