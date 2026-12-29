using System.Globalization;
using SystemTrace.Core.Analysis;
using SystemTrace.Storage;

namespace SystemTrace.Cli;

internal static class CompareOutput
{
    public static void WriteText(TextWriter writer, BeforeAfterComparison comparison, string label, SnapshotEntry? before, SnapshotEntry? after)
    {
        writer.WriteLine($"Comparing before and after {TextFormat.DateTime(comparison.Pivot)} ({label})");
        writer.WriteLine($"  Before: {TextFormat.DateTime(comparison.BeforeStart)} .. {TextFormat.DateTime(comparison.Pivot)}  ({Recorded(comparison.BeforeRecorded, comparison.BeforeLength)})");
        writer.WriteLine($"  After:  {TextFormat.DateTime(comparison.Pivot)} .. {TextFormat.DateTime(comparison.AfterEnd)}  ({Recorded(comparison.AfterRecorded, comparison.AfterLength)})");

        var minimum = BeforeAfterComparison.MinimumPeriod.TotalDays;
        if (comparison.BeforeRecorded + comparison.AfterRecorded < (comparison.AfterEnd - comparison.BeforeStart) * 0.95)
        {
            writer.WriteLine("  Part of this time has no crash records, so what happened then isn't known. Rates count only recorded days.");
        }

        var (shortBefore, shortAfter) = (comparison.BeforeRecorded < BeforeAfterComparison.MinimumPeriod, comparison.AfterRecorded < BeforeAfterComparison.MinimumPeriod);
        if (shortBefore || shortAfter)
        {
            var side = (shortBefore, shortAfter) switch { (true, true) => "Both sides have", (true, _) => "The time before has", _ => "The time after has" };
            writer.WriteLine($"  {side} less than {minimum:0} days of crash records, too little for a crash rate: intermittent problems can go");
            writer.WriteLine("  that long without occurring, so zero occurrences would not mean the change helped.");
        }

        writer.WriteLine();
        writer.WriteLine("Configuration changes:");
        if (before is null || after is null)
        {
            writer.WriteLine($"  Unknown: needs a saved snapshot on each side ({(before is null ? "none before" : "one before")}, {(after is null ? "none after" : "one after")}).");
            writer.WriteLine("  Snapshots are saved whenever 'systemtrace config' or 'systemtrace report' sees a changed configuration.");
        }
        else if (comparison.ConfigurationChanges.Count == 0)
        {
            writer.WriteLine($"  None between snapshot #{before.Id} ({TextFormat.DateTime(before.TakenAt)}) and #{after.Id} ({TextFormat.DateTime(after.TakenAt)}).");
        }
        else
        {
            writer.WriteLine($"  Snapshot #{before.Id} ({TextFormat.DateTime(before.TakenAt)}) -> #{after.Id} ({TextFormat.DateTime(after.TakenAt)}):");
            foreach (var change in comparison.ConfigurationChanges)
            {
                writer.WriteLine($"    {change.Path}: {change.Before ?? "null"} -> {change.After ?? "null"}");
            }
        }

        writer.WriteLine();
        writer.WriteLine($"  {"Finding",-71} {"Before",6} {"After",6}   per 30 days (before / after)");
        foreach (var finding in comparison.Findings)
        {
            var title = TextFormat.Truncate(finding.Title.Replace("Microsoft-Windows-", string.Empty, StringComparison.Ordinal), 60);
            writer.WriteLine($"  [{finding.ShortId}]  {title,-61} {finding.CountBefore,6} {finding.CountAfter,6}   {Rate(finding.RatePer30DaysBefore)} / {Rate(finding.RatePer30DaysAfter)}");
        }

        writer.WriteLine();
        writer.WriteLine("  Fewer occurrences after a change is consistent with it helping, not proof: other things may have changed too.");
    }

    private static string Recorded(TimeSpan recorded, TimeSpan length) =>
        recorded < length * 0.95 ? $"crash records for {Days(recorded)} of {Days(length)}" : Days(length);

    private static string Days(TimeSpan span) =>
        string.Create(CultureInfo.InvariantCulture, $"{span.TotalDays:0.0} days");

    private static string Rate(double? rate) =>
        rate is { } r ? r.ToString("0.0", CultureInfo.InvariantCulture) : "-";
}
