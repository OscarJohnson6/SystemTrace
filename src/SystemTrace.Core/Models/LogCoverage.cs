namespace SystemTrace.Core.Models;

/// <summary>
/// A period one system log was collected for without anything missing. A log has several when SystemTrace wasn't opened
/// for so long that Windows overwrote records in between: nothing is known about the time between two periods.
/// </summary>
public sealed record LogCoverage(string Channel, DateTimeOffset From, DateTimeOffset To)
{
    /// <summary>The log Windows records crashes, shutdowns and hardware errors in.</summary>
    public const string CrashLog = "System";

    /// <summary>
    /// How much of a period one log has records for. The rest is unknown, which isn't the same as quiet.
    /// </summary>
    public static TimeSpan Recorded(IEnumerable<LogCoverage> coverage, string channel, DateTimeOffset from, DateTimeOffset to) =>
        coverage.Where(c => c.Channel == channel && c.Overlaps(from, to)) // Periods of one log never overlap each other.
            .Aggregate(TimeSpan.Zero, (sum, c) => sum + ((c.To < to ? c.To : to) - (c.From > from ? c.From : from)));

    public bool Overlaps(DateTimeOffset start, DateTimeOffset end) => From < end && To >= start;
}
