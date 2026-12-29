using SystemTrace.Core.Analysis;
using SystemTrace.Core.Models;

namespace SystemTrace.Core.Tests;

public class UsageFindingsTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(200, 20, true)] // Pauses in 10% of readings.
    [InlineData(200, 9, false)] // Too few to mean anything.
    [InlineData(1000, 20, false)] // Rare in a long recording.
    [InlineData(40, 20, false)] // Too short a recording.
    public void OnlyADriveThatKeepsPausingIsMentioned(int samples, int slow, bool expected)
    {
        var readings = Enumerable.Range(0, samples)
            .Select(i => new MetricSample(Start.AddSeconds(i), new Dictionary<string, double> { [MetricNames.DiskLatency("0")] = i < slow ? 400 : 0.3 }))
            .ToList();

        var problems = UsageFindings.SlowDrives(Session(samples), readings, null);

        Assert.Equal(expected, problems.Count == 1);
        if (expected)
        {
            Assert.Contains("20 of 200", problems[0].Seen, StringComparison.Ordinal);
            Assert.Equal("Your disk 0 kept pausing", problems[0].Title);
        }
    }

    [Fact]
    public void HeavyProgramsAreQuestionsAndLightOnesAreNot()
    {
        var samples = Enumerable.Range(0, 30).Select(i => new ProcessSample(Start.AddSeconds(i * 5),
        [
            new ProcessUsage("game", 1, 30, 1, null) { GpuPercent = 96 },
            new ProcessUsage("helper", 1, 40, 1, null),
            new ProcessUsage("browser", 9, 5, 1, null) { GpuPercent = 10 },
            new ProcessUsage("SystemTrace", 1, 90, 1, null),
        ])).ToList();

        var questions = UsageFindings.HeavyPrograms(Session(150), samples);

        Assert.Equal(["game used 96% of your graphics card", "helper used 40% of your processor"], questions.Select(q => q.Title).Order());
        Assert.Contains("graphics settings", questions.Single(q => q.Title.StartsWith("game", StringComparison.Ordinal)).IfNot[0], StringComparison.Ordinal);
        Assert.Contains("update it", questions.Single(q => q.Title.StartsWith("helper", StringComparison.Ordinal)).IfNot[0], StringComparison.Ordinal);
        Assert.Empty(UsageFindings.HeavyPrograms(Session(150), samples.Take(5).ToList()));
    }

    [Fact]
    public void NewStartupProgramsLeaveOutDisabledAndAlreadyAcceptedOnes()
    {
        InventoryDifference Added(string name, string? setting = null, InventoryCategory category = InventoryCategory.Startup) =>
            new(category, InventoryChangeKind.Added, null, new InventoryItem(category, name, name, null, null, null, null, setting, null));

        var question = UsageFindings.NewStartupPrograms(
            [Added("Chat"), Added("Known"), Added("Off", "Disabled"), Added("Driver", null, InventoryCategory.Driver)], Start, k => k.EndsWith("KNOWN", StringComparison.Ordinal));

        Assert.Equal("Chat now starts with Windows", question!.Title);
        Assert.Null(UsageFindings.NewStartupPrograms([Added("Known")], Start, _ => true));
    }

    private static RecordingSession Session(int samples) => new(6, Start, Start.AddSeconds(samples), TimeSpan.FromSeconds(1), samples);
}
