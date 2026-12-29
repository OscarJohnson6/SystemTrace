using System.Collections.Concurrent;
using System.Text.Json;
using SystemTrace.Core.Analysis;
using SystemTrace.Core.Models;
using SystemTrace.Storage;

namespace SystemTrace.Services;

/// <summary>
/// Everything worth looking at, from all of SystemTrace's sources: the system's logs, recordings, deep scans and the hardware.
/// The user's answers are ordinary resolutions with their own keys, so they needed no new table.
/// </summary>
public static class ProblemLoader
{
    /// <summary>Reading every saved sample gets slow, and older recordings say less about the PC now.</summary>
    private const int RecordingsToCheck = 3;

    /// <summary>
    /// What finished recordings showed, because they can't change and reading hours of samples at every refresh is slow.
    /// The session's times are part of the key: after deleting all data, recording numbers start again at 1.
    /// </summary>
    private static readonly ConcurrentDictionary<(string Database, RecordingSession Session, string Drives), RecordingFindings> Checked = new();

    private sealed record RecordingFindings(IReadOnlyList<Problem> SlowDrives, IReadOnlyList<NormalQuestion> HeavyPrograms);

    private const string NotNormalSetting = "problems.not_normal";

    public static ProblemReview Load(HistoryStore store, EventOverview overview, ConfigurationSnapshot? hardware)
    {
        var resolutions = store.GetResolutions();
        var notNormal = GetNotNormal(store);
        var problems = ProblemBuilder.FromLogs(overview.Analysis, overview.Findings, overview.ChangesWithLead, overview.HistoryStart).ToList();
        var questions = new List<NormalQuestion>();

        var sessions = store.GetRecordingSessions().OrderByDescending(s => s.StartedAt).ToList();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var session in sessions.Where(s => InPeriod(s.StartedAt, overview)).Take(RecordingsToCheck))
        {
            // Until the next recording starts, so a session that never stopped cleanly is still read to its end.
            var end = session.StoppedAt ?? sessions.LastOrDefault(s => s.StartedAt > session.StartedAt)?.StartedAt.AddTicks(-1) ?? DateTimeOffset.Now;

            // The newest recording that shows something wins; answers given after a recording cover it.
            var found = Check(store, session, end, hardware);
            foreach (var problem in found.SlowDrives)
            {
                if (seen.Add(problem.Id) && !IsAnswered(resolutions, problem.Id, session.StartedAt))
                {
                    var fixedAt = resolutions.GetValueOrDefault(problem.Id)?.ResolvedAt;
                    problems.Add(fixedAt is { } at
                        ? problem with { CameBack = $"You marked this as fixed on {ProblemBuilder.Day(at)}, but a later recording shows it again." }
                        : problem);
                }
            }

            questions.AddRange(found.HeavyPrograms
                .Where(q => seen.Add(q.Id) && !IsAnswered(resolutions, q.Id, session.StartedAt)));
        }

        var scan = store.GetInventories().LastOrDefault();
        if (scan is not null && InPeriod(scan.TakenAt, overview) && DeepScan.Compare(store, scan.Id) is { Previous: not null } comparison
            && UsageFindings.NewStartupPrograms(comparison.Differences, scan.TakenAt, key => IsAnswered(resolutions, key, scan.TakenAt)) is { } startup)
        {
            questions.Add(startup);
        }

        problems.AddRange(questions.Where(q => notNormal.Contains(q.Id)).Select(UsageFindings.AsProblem));
        questions.RemoveAll(q => notNormal.Contains(q.Id));

        if (hardware is not null && ProblemBuilder.MemorySpeed(hardware, resolutions) is { } memory)
        {
            problems.Add(memory);
        }

        return new ProblemReview(problems.OrderBy(p => p.Urgency).ToList(), questions)
        {
            Settled = resolutions.Values
                .OrderByDescending(r => r.ResolvedAt)
                .Select(r => new SettledItem(TitleFor(r.Key), r))
                .ToList(),
            LastRecording = sessions.FirstOrDefault()?.StartedAt,
            LastDeepScan = scan?.TakenAt,
        };
    }

    private static RecordingFindings Check(HistoryStore store, RecordingSession session, DateTimeOffset end, ConfigurationSnapshot? hardware)
    {
        RecordingFindings Read() => new(
            UsageFindings.SlowDrives(session, store.GetSamples(session.StartedAt, end), hardware),
            UsageFindings.HeavyPrograms(session, store.GetProcessSamples(session.StartedAt, end)));

        // One without an end may still be running. Drive letters are part of the text, so of the key too.
        var drives = string.Join('|', hardware?.Disks.Select(d => $"{d.Number}{string.Concat(d.DriveLetters)}") ?? []);
        return session.StoppedAt is null ? Read() : Checked.GetOrAdd((store.DatabasePath, session, drives), _ => Read());
    }

    /// <summary>Marks a problem or question as dealt with.</summary>
    /// <returns>Puts everything back as it was, including an earlier answer this one replaced.</returns>
    public static Action<HistoryStore> Settle(HistoryStore store, string id, IReadOnlyList<string> keys, ResolutionKind kind, DateTimeOffset at)
    {
        var before = store.GetResolutions();
        var wasNotNormal = GetNotNormal(store).Contains(id);
        foreach (var key in keys)
        {
            store.SetResolution(new FindingResolution(key, at, before.GetValueOrDefault(key)?.Note) { Kind = kind });
        }

        SetNotNormal(store, id, false);
        return undoStore =>
        {
            foreach (var key in keys)
            {
                if (before.TryGetValue(key, out var earlier))
                {
                    undoStore.SetResolution(earlier);
                }
                else
                {
                    undoStore.RemoveResolution(key);
                }
            }

            SetNotNormal(undoStore, id, wasNotNormal);
        };
    }

    /// <summary>The user's "no, that's not normal": the question counts as a problem from now on.</summary>
    public static void SetNotNormal(HistoryStore store, string id, bool notNormal)
    {
        var ids = GetNotNormal(store);
        if (notNormal ? ids.Add(id) : ids.Remove(id))
        {
            store.SetSetting(NotNormalSetting, JsonSerializer.Serialize(ids));
        }
    }

    /// <summary>Forgets every answer, so everything still present is shown again.</summary>
    /// <returns>How many fixed, ignored and normal marks were removed.</returns>
    public static int ClearAnswers(HistoryStore store)
    {
        store.SetSetting(NotNormalSetting, string.Empty);
        return store.ClearResolutions();
    }

    private static HashSet<string> GetNotNormal(HistoryStore store) =>
        store.GetSetting(NotNormalSetting) is { Length: > 0 } json
            ? JsonSerializer.Deserialize<HashSet<string>>(json) ?? []
            : [];

    private static bool InPeriod(DateTimeOffset at, EventOverview overview) =>
        (overview.Since is null || at >= overview.Since) && (overview.Until is null || at <= overview.Until);

    private static bool IsAnswered(Dictionary<string, FindingResolution> resolutions, string key, DateTimeOffset seenAt) =>
        resolutions.GetValueOrDefault(key) is { } r && (r.Kind == ResolutionKind.Ignored || seenAt <= r.ResolvedAt);

    /// <summary>Words for a finding's key, also when it's from outside the period shown.</summary>
    internal static string TitleFor(string key)
    {
        var separator = key.IndexOf(':', StringComparison.Ordinal);
        var (type, rest) = separator < 0 ? (key, string.Empty) : (key[..separator], key[(separator + 1)..]);
        var last = rest[(rest.IndexOf(':', StringComparison.Ordinal) + 1)..];
        return type switch
        {
            "event" when rest.Split('|', 4) is [var kind, _, var id, var subject]
                && Enum.TryParse<EventKind>(kind, out var k) && int.TryParse(id, out var eventId) => PlainText.Event(k, eventId, subject),
            "crash" when Enum.TryParse<CrashKind>(rest, out var crash) => CrashKindText.Describe(crash),
            "crash" => $"Windows crash {rest}",
            "test" => $"{rest} found errors",
            "recording" when rest.StartsWith("slow-drive:", StringComparison.Ordinal) => $"Disk {last} pausing",
            "recording" => $"{last} using a lot of the PC",
            "scan" => $"{last} starting with Windows",
            "hardware" => "Memory speed",
            _ => key,
        };
    }
}
