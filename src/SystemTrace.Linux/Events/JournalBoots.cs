using System.Globalization;
using System.Text.RegularExpressions;
using SystemTrace.Core.Models;

namespace SystemTrace.Linux.Events;

/// <summary>One start of the system, from its first to its last record.</summary>
internal sealed record JournalBoot(string Id, DateTimeOffset First, DateTimeOffset Last);

/// <summary>
/// Finds starts that ended without a shutdown. Linux logs no "the last shutdown was unexpected" as Windows does, so it's
/// read from what is missing: a system that shuts down says so in its last records.
/// </summary>
internal static partial class JournalBoots
{
    /// <summary>Records only a shutdown writes: the shutdown request, its last steps, and the log itself closing.</summary>
    public static IReadOnlyList<string> ShutdownMatches { get; } =
    [
        $"MESSAGE_ID={JournalCatalog.ShutdownStarted}",
        $"MESSAGE_ID={JournalCatalog.JournalStopped}",
        "UNIT=shutdown.target",
        "UNIT=umount.target",
        "UNIT=final.target",
    ];

    /// <summary>
    /// The log also closes once early in every start, so a marker only counts near the end. Long, because a service that
    /// won't stop can hold a shutdown up for minutes; too short would call an ordinary shutdown a crash.
    /// </summary>
    private static readonly TimeSpan ShutdownTime = TimeSpan.FromMinutes(10);

    /// <param name="text">"journalctl --list-boots", run with LC_ALL=C and TZ=UTC so the dates have one format.</param>
    public static IReadOnlyList<JournalBoot> Parse(string text) =>
        BootLine().Matches(text)
            .Select(m => new JournalBoot(m.Groups["id"].Value, Time(m.Groups["first"].Value), Time(m.Groups["last"].Value)))
            .OrderBy(b => b.Last)
            .ToList();

    public static IEnumerable<DiagnosticEvent> UncleanEnds(IReadOnlyList<JournalBoot> boots, IEnumerable<JournalRecord> shutdownRecords)
    {
        var markers = shutdownRecords.ToLookup(r => r.BootId, r => r.Time, StringComparer.Ordinal);
        foreach (var (boot, next) in boots.Zip(boots.Skip(1)))
        {
            if (markers[boot.Id].Any(t => boot.Last - t <= ShutdownTime))
            {
                continue;
            }

            // As on Windows, the time is when it was noticed: the next start. A PC without a clock battery can start in the past.
            var noticed = next.First > boot.Last ? next.First : boot.Last;
            yield return new DiagnosticEvent("systemd", LogCoverage.CrashLog, 0, noticed, EventSeverity.Critical, EventKind.UnexpectedShutdown)
            {
                RecordId = 0,
                Detail = $"The log of the start before ends at {boot.Last:yyyy-MM-dd HH:mm:ss}, without a shutdown.",
            };
        }
    }

    private static DateTimeOffset Time(string utc) =>
        DateTimeOffset.ParseExact(utc, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal).ToLocalTime();

    // " -1 0123...  Tue 2026-12-29 02:40:55 UTC Tue 2026-12-29 02:57:35 UTC"; older versions put a dash between the dates.
    [GeneratedRegex(@"^\s*-?\d+\s+(?<id>[0-9a-f]{32})\s+\w{3} (?<first>\d{4}-\d\d-\d\d \d\d:\d\d:\d\d) UTC\W+\w{3} (?<last>\d{4}-\d\d-\d\d \d\d:\d\d:\d\d) UTC", RegexOptions.Multiline)]
    private static partial Regex BootLine();
}
