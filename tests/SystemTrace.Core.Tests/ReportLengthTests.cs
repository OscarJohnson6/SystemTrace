using System.Text.Json;
using System.Text.Json.Nodes;
using SystemTrace.Core.Analysis;
using SystemTrace.Core.Models;
using SystemTrace.Core.Reporting;

namespace SystemTrace.Core.Tests;

public sealed class ReportLengthTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    private static ChangeGroup Change(string name, bool minor, int times) =>
        new(ChangeType.DriverInstalled, name, null, minor, Start, Start.AddDays(times - 1), times, Enumerable.Range(0, times).Select(i => Start.AddDays(i)).ToList(), false, null);

    [Fact]
    public void ARepeatedChangeKeepsItsCountAndNewestTimes()
    {
        var change = Assert.Single(ReportChanges.Notable([Change("driver", false, 600), Change("definitions", true, 3)]));

        Assert.Equal(600, change.CountInPeriod);
        Assert.Equal(ReportChanges.MaxTimes, change.LatestTimes!.Count);
        Assert.Equal(change.LastSeen, change.LatestTimes[^1]);
        Assert.Null(Assert.Single(ReportChanges.Notable([Change("once", false, 1)])).LatestTimes);
    }

    [Fact]
    public void RoutineChangesAreCountedAndOnlyTheNewestListed()
    {
        var routine = ReportChanges.Routine(Enumerable.Range(1, 30).Select(i => Change($"update {i}", true, i)));

        Assert.Equal(30, routine.Count);
        Assert.Equal(ReportChanges.MaxRoutine, routine.Newest.Count);
        Assert.Equal("update 30", routine.Newest[0].Name);
        Assert.Equal(0, ReportChanges.Routine([Change("driver", false, 1)]).Count);
    }

    [Fact]
    public void DriversInEveryDumpAreListedOnceAndNoneIsLost()
    {
        DumpAnalysis Dump(params string[] drivers) => new("a.dmp", "a.dmp", 1, Start, Start)
        {
            Header = new DumpHeaderInfo(10, 26100, null, 8, new BugCheck(0x1A, 0, 0, 0, 0), 4, null, drivers),
        };

        var (shared, dumps) = ReportChanges.ShareDrivers([Dump("nt.exe", "a.sys"), Dump("NT.exe", "b.sys")]);

        Assert.Equal(["nt.exe"], shared);
        Assert.Equal(["a.sys"], dumps[0].Header!.LoadedDrivers);
        Assert.Equal(["b.sys"], dumps[1].Header!.LoadedDrivers);
        var (none, single) = ReportChanges.ShareDrivers([Dump("nt.exe")]);
        Assert.Empty(none);
        Assert.Equal(["nt.exe"], single[0].Header!.LoadedDrivers);
    }

    [Fact]
    public void OnlyDataWithAValueIsKept() =>
        Assert.Equal(["Code"], ReportChanges.WithValue(new Dictionary<string, string> { ["Code"] = "239", ["A"] = "0", ["B"] = "false", ["C"] = "0x0", ["D"] = "" }).Keys);

    [Fact]
    public void LayoutChangesOnlyWhitespace()
    {
        var rows = Enumerable.Range(0, 50).Select(i => new { name = $"C:\\x\\é \"{i}\" <&>", value = i * 0.1, none = (string?)null, empty = Array.Empty<int>() });
        var json = JsonSerializer.Serialize(new { rows, nothing = new { }, big = 9007199254740993L }, Indented);

        var laidOut = JsonLayout.Format(json);

        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(json), JsonNode.Parse(laidOut)));
        Assert.Contains("9007199254740993", laidOut, StringComparison.Ordinal);
        Assert.Equal(56, laidOut.Split('\n').Length); // One line per row, plus the sections and their brackets.
    }
}
