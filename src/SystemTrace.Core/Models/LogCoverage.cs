namespace SystemTrace.Core.Models;

/// <summary>
/// A period one system log was collected for without anything missing. A log has several when SystemTrace wasn't opened
/// for so long that Windows overwrote records in between: nothing is known about the time between two periods.
/// </summary>
public sealed record LogCoverage(string Channel, DateTimeOffset From, DateTimeOffset To)
{
    /// <summary>The log Windows records crashes, shutdowns and hardware errors in.</summary>
    public const string CrashLog = "System";

    public bool Overlaps(DateTimeOffset start, DateTimeOffset end) => From < end && To >= start;
}
