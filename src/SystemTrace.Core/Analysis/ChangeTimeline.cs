using System.Text.RegularExpressions;
using SystemTrace.Core.Models;

namespace SystemTrace.Core.Analysis;

/// <summary>
/// One thing that changed, however many times Windows logged it. A program that registers its driver each time
/// it starts (CPU-Z, anti-cheat, motherboard utilities) produces one group with a count, not a hundred changes.
/// </summary>
/// <param name="FirstSeen">The earliest occurrence in all of the history, not just the period shown.</param>
/// <param name="TimesInPeriod">When it occurred within the period shown, oldest first.</param>
/// <param name="AtLogStart">
/// The first occurrence is at the very start of what the logs hold, so it may be older than that: the logs
/// can't say when it really first appeared.
/// </param>
/// <param name="Path">The installed file, for drivers and services.</param>
public sealed record ChangeGroup(
    ChangeType Type,
    string Name,
    string? Version,
    bool Minor,
    DateTimeOffset FirstSeen,
    DateTimeOffset LastSeen,
    int TotalCount,
    IReadOnlyList<DateTimeOffset> TimesInPeriod,
    bool AtLogStart,
    string? Path)
{
    /// <summary>
    /// The version of the same thing logged before this one; null when none was, which doesn't mean it's new: the logs only
    /// reach back so far, and drivers registered as services are logged without a version.
    /// </summary>
    public string? EarlierVersion { get; init; }

    /// <summary>It first appeared within the period shown: a real change then, not a repeat of something older.</summary>
    public bool IsNewInPeriod(DateTimeOffset? since) => since is null || FirstSeen >= since;
}

/// <summary>Changes of one type made together, newest first; usually a single change.</summary>
public sealed record ChangeBurst(IReadOnlyList<ChangeGroup> Changes)
{
    public ChangeGroup Newest => Changes[0];

    public ChangeType Type => Newest.Type;

    /// <summary>When it happened: the newest change's last occurrence in the period.</summary>
    public DateTimeOffset Time => Newest.TimesInPeriod[^1];

    public bool Minor => Changes.All(c => c.Minor);
}

/// <summary>Groups change events (updates, drivers, services, programs) for a period. Pure, so it is tested with made-up events.</summary>
public static partial class ChangeTimeline
{
    /// <summary>A first occurrence this close to the oldest stored event from the same log counts as "at the start of the logs".</summary>
    private static readonly TimeSpan LogStartTolerance = TimeSpan.FromHours(1);

    /// <param name="history">All stored events (any kind; non-change events are ignored), so first appearances are known.</param>
    /// <param name="since">Start of the period; null for all history.</param>
    /// <param name="until">End of the period; null for now.</param>
    /// <returns>Groups with at least one occurrence in the period, newest last occurrence first.</returns>
    public static IReadOnlyList<ChangeGroup> Build(IEnumerable<DiagnosticEvent> history, DateTimeOffset? since, DateTimeOffset? until)
    {
        var all = history.ToList();

        // Where each log's stored history begins, to tell "first installed then" from "first logged then".
        var logStart = all
            .GroupBy(e => (e.Provider, e.Channel))
            .ToDictionary(g => g.Key, g => g.Min(e => e.Timestamp));

        bool InPeriod(DateTimeOffset t) => (since is null || t >= since) && (until is null || t <= until);

        var groups = all
            .Where(e => e.Change is not null)
            .GroupBy(e => (e.Change!.Type, e.Change.Name, Version: e.Change.Type is ChangeType.DriverInstalled or ChangeType.ServiceInstalled ? null : e.Change.Version))
            .Select(g =>
            {
                var ordered = g.OrderBy(e => e.Timestamp).ToList();
                var first = ordered[0];
                var inPeriod = ordered.Select(e => e.Timestamp).Where(InPeriod).ToList();
                // A log that names the replaced version leaves no doubt that this was the change itself.
                var atLogStart = first.Change!.PreviousVersion is null && first.Timestamp - logStart[(first.Provider, first.Channel)] <= LogStartTolerance;
                return new ChangeGroup(
                    g.Key.Type,
                    g.Key.Name,
                    g.Key.Version,
                    first.Change.Minor,
                    first.Timestamp,
                    ordered[^1].Timestamp,
                    ordered.Count,
                    inPeriod,
                    atLogStart,
                    ordered[^1].FilePath) { EarlierVersion = first.Change.PreviousVersion };
            })
            .ToList();

        // Earlier versions are looked up in all of history, not only in the period shown.
        var versions = groups
            .Where(c => c.Version is not null && c.Type != ChangeType.ProgramRemoved)
            .ToLookup(c => (c.Type, Product(c)));
        return groups
            .Where(c => c.TimesInPeriod.Count > 0)
            .Select(c => c.EarlierVersion is not null || c.Version is null || c.Type == ChangeType.ProgramRemoved
                ? c
                : c with { EarlierVersion = versions[(c.Type, Product(c))].Where(e => e.FirstSeen < c.FirstSeen && e.Version != c.Version).MaxBy(e => e.FirstSeen)?.Version })
            .OrderByDescending(c => c.TimesInPeriod[^1])
            .ToList();
    }

    /// <summary>
    /// The name without its version, month and KB number, so this month's update matches last month's. A program with its
    /// version in its name is often installed next to other versions (.NET 8 and 10), so there the major version stays.
    /// </summary>
    private static string Product(ChangeGroup change)
    {
        var name = VersionText().Replace(change.Name, " ");
        name = string.Join(' ', name.Split(' ', StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();
        var sideBySide = change.Type == ChangeType.ProgramInstalled && VersionNumber().IsMatch(change.Name);
        return sideBySide ? $"{name}|{change.Version!.Split('.')[0]}" : name;
    }

    [GeneratedRegex(@"^\d{4}-\d{2}\s|\(?KB\d+\)?|\(?\bv?\d+(\.\d+)+\)?", RegexOptions.IgnoreCase)]
    private static partial Regex VersionText();

    [GeneratedRegex(@"\d+(\.\d+)+")]
    private static partial Regex VersionNumber();

    /// <summary>Changes of one type this close together come from one installation, e.g. an SDK installing 30 packages.</summary>
    public static readonly TimeSpan BurstGap = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Joins changes of the same type made within <see cref="BurstGap"/> of each other into one entry, so one installer
    /// run reads as one change. Drivers are never joined: each one matters on its own for stability.
    /// </summary>
    /// <param name="groups">From <see cref="Build"/>: newest last occurrence first.</param>
    public static IReadOnlyList<ChangeBurst> Bursts(IReadOnlyList<ChangeGroup> groups)
    {
        var bursts = new List<ChangeBurst>();
        List<ChangeGroup>? current = null;
        foreach (var group in groups)
        {
            var joins = current is not null
                && current[0].Type == group.Type
                && group.Type is not (ChangeType.DriverInstalled or ChangeType.DriverUpdate)
                && current[^1].TimesInPeriod[^1] - group.TimesInPeriod[^1] <= BurstGap;
            if (joins)
            {
                current!.Add(group);
                continue;
            }

            current = [group];
            bursts.Add(new ChangeBurst(current));
        }

        return bursts;
    }

    public static string Describe(ChangeType type) => type switch
    {
        ChangeType.WindowsUpdate => "Windows update",
        ChangeType.DriverUpdate => "Driver update",
        ChangeType.DriverInstalled => "Driver registered",
        ChangeType.ServiceInstalled => "Service registered",
        ChangeType.ProgramInstalled => "Program installed",
        ChangeType.ProgramRemoved => "Program removed",
        _ => type.ToString(),
    };
}
