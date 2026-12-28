using SystemTrace.Core.Analysis;
using SystemTrace.Core.Models;

namespace SystemTrace.Core.Reporting;

/// <param name="CountInPeriod">How often it was logged within the period; <paramref name="TotalCount"/> covers all of history.</param>
/// <param name="LatestTimes">The newest occurrences in the period, oldest first; null when it happened once, at FirstSeen.</param>
public sealed record ReportChange(
    ChangeType Type,
    string Name,
    string? Version,
    string? EarlierVersion,
    DateTimeOffset FirstSeen,
    DateTimeOffset LastSeen,
    bool AtLogStart,
    int TotalCount,
    int CountInPeriod,
    IReadOnlyList<DateTimeOffset>? LatestTimes,
    string? Path);

/// <summary>Defender definitions, Store apps and the like: too many to list, and rarely the reason for anything.</summary>
public sealed record ReportRoutineChanges(int Count, DateTimeOffset? First, DateTimeOffset? Last, IReadOnlyList<ReportRoutineChange> Newest);

public sealed record ReportRoutineChange(DateTimeOffset LastSeen, string Name);

/// <summary>Shortens the parts of a report that repeat themselves. Whatever is left out is counted or explained in the file.</summary>
public static class ReportChanges
{
    public const int MaxTimes = 5;
    public const int MaxRoutine = 20;

    public static IReadOnlyList<ReportChange> Notable(IEnumerable<ChangeGroup> changes) =>
        changes.Where(c => !c.Minor).Select(c => new ReportChange(
            c.Type,
            c.Name,
            c.Version,
            c.EarlierVersion,
            Second(c.FirstSeen),
            Second(c.LastSeen),
            c.AtLogStart,
            c.TotalCount,
            c.TimesInPeriod.Count,
            c.TotalCount == 1 ? null : c.TimesInPeriod.TakeLast(MaxTimes).Select(Second).ToList(),
            c.Path)).ToList();

    public static ReportRoutineChanges Routine(IEnumerable<ChangeGroup> changes)
    {
        var minor = changes.Where(c => c.Minor).OrderByDescending(c => c.TimesInPeriod[^1]).ToList();
        return new ReportRoutineChanges(
            minor.Count,
            minor.Count == 0 ? null : Second(minor.Min(c => c.TimesInPeriod[0])),
            minor.Count == 0 ? null : Second(minor[0].TimesInPeriod[^1]),
            minor.Take(MaxRoutine).Select(c => new ReportRoutineChange(Second(c.TimesInPeriod[^1]), c.Name)).ToList());
    }

    /// <summary>
    /// Dumps from one PC list nearly the same few hundred drivers. Those in every dump are listed once, and each dump
    /// keeps only the others. With fewer than two dumps there's nothing to share.
    /// </summary>
    public static (IReadOnlyList<string> Shared, IReadOnlyList<DumpAnalysis> Dumps) ShareDrivers(IReadOnlyList<DumpAnalysis> dumps)
    {
        var lists = dumps.Select(d => d.Header?.LoadedDrivers).OfType<IReadOnlyList<string>>().Where(l => l.Count > 0).ToList();
        if (lists.Count < 2)
        {
            return ([], dumps);
        }

        var inAll = lists.Skip(1).Aggregate(
            new HashSet<string>(lists[0], StringComparer.OrdinalIgnoreCase),
            (set, list) =>
            {
                set.IntersectWith(list);
                return set;
            });
        return (
            lists[0].Where(inAll.Contains).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            dumps.Select(d => d.Header is { } h ? d with { Header = h with { LoadedDrivers = h.LoadedDrivers.Where(x => !inAll.Contains(x)).ToList() } } : d).ToList());
    }

    /// <summary>Windows' power event carries twenty fields that are nearly always zero; the ones with a value are what matters.</summary>
    public static IReadOnlyDictionary<string, string> WithValue(IReadOnlyDictionary<string, string> data) =>
        data.Where(d => d.Value is not ("" or "0" or "0x0" or "false")).ToDictionary(d => d.Key, d => d.Value);

    private static DateTimeOffset Second(DateTimeOffset t) => new(t.Ticks - (t.Ticks % TimeSpan.TicksPerSecond), t.Offset);
}
