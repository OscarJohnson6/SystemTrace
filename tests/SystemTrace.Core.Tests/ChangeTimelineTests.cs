using SystemTrace.Core.Analysis;
using SystemTrace.Core.Models;

namespace SystemTrace.Core.Tests;

public class ChangeTimelineTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 8, 0, 0, TimeSpan.FromHours(-6));

    [Fact]
    public void ADriverRegisteredEveryLaunchIsOneGroupThatKnowsItIsntNew()
    {
        // The log starts with this driver's first registration, then it repeats.
        var history = Enumerable.Range(0, 5)
            .Select(i => Change(Now.AddDays(-60 + (i * 14)), ChangeType.DriverInstalled, "IOMap", provider: "Service Control Manager"))
            .ToList();

        var group = Assert.Single(ChangeTimeline.Build(history, Now.AddDays(-30), null));

        Assert.Equal(5, group.TotalCount);
        Assert.Equal(2, group.TimesInPeriod.Count);
        Assert.Equal(Now.AddDays(-60), group.FirstSeen);
        Assert.False(group.IsNewInPeriod(Now.AddDays(-30)));
        Assert.True(group.AtLogStart);
    }

    [Fact]
    public void ALoggedReplacementIsCertainEvenAtTheStartOfTheLog()
    {
        var update = Change(Now.AddDays(-2), ChangeType.DriverUpdate, "linux-image", provider: "dpkg");

        var group = Assert.Single(ChangeTimeline.Build([update with { Change = update.Change! with { Version = "6.12", PreviousVersion = "6.11" } }], null, null));

        Assert.False(group.AtLogStart);
        Assert.Equal("6.11", group.EarlierVersion);
    }

    [Fact]
    public void ChangesOnlyBeforeThePeriodAreLeftOutAndNewOnesAreNotAtLogStart()
    {
        var history = new[]
        {
            Change(Now.AddDays(-50), ChangeType.WindowsUpdate, "Old update", provider: "Microsoft-Windows-WindowsUpdateClient"),
            Change(Now.AddDays(-2), ChangeType.WindowsUpdate, "2026-11 Security Update (KB5132061)", provider: "Microsoft-Windows-WindowsUpdateClient"),
        };

        var group = Assert.Single(ChangeTimeline.Build(history, Now.AddDays(-7), null));

        Assert.Equal("2026-11 Security Update (KB5132061)", group.Name);
        Assert.True(group.IsNewInPeriod(Now.AddDays(-7)));
        Assert.False(group.AtLogStart);
    }

    [Fact]
    public void OneInstallerRunIsOneBurstButDriversStayOnTheirOwn()
    {
        var history = new[]
        {
            Change(Now.AddMinutes(-60), ChangeType.ProgramInstalled, "Microsoft .NET Runtime"),
            Change(Now.AddMinutes(-59), ChangeType.ProgramInstalled, "Microsoft .NET Host"),
            Change(Now.AddMinutes(-58), ChangeType.ProgramInstalled, "Microsoft .NET Toolset"),
            Change(Now.AddMinutes(-20), ChangeType.DriverInstalled, "cpuz160"),
            Change(Now.AddMinutes(-19), ChangeType.DriverInstalled, "BEDaisy"),
            Change(Now.AddMinutes(-10), ChangeType.ProgramInstalled, "Corsair Device Control Service"),
        };

        var bursts = ChangeTimeline.Bursts(ChangeTimeline.Build(history, Now.AddDays(-1), null));

        Assert.Equal(
            [["Corsair Device Control Service"], ["BEDaisy"], ["cpuz160"], ["Microsoft .NET Toolset", "Microsoft .NET Host", "Microsoft .NET Runtime"]],
            bursts.Select(b => b.Changes.Select(c => c.Name).ToArray()).ToArray());
    }

    [Theory]
    [InlineData(ChangeType.ProgramInstalled, "Tool", "1.0", "Tool", "1.1", "1.0")]
    [InlineData(ChangeType.WindowsUpdate, "2026-11 Security Update (KB5000001)", "KB5000001", "2026-12 Security Update (KB5000002)", "KB5000002", "KB5000001")]
    [InlineData(ChangeType.ProgramInstalled, "Runtime - 8.0.1", "8.0.1", "Runtime - 8.0.2", "8.0.2", "8.0.1")]
    [InlineData(ChangeType.ProgramInstalled, "Runtime - 8.0.1", "8.0.1", "Runtime - 10.0.1", "10.0.1", null)] // Installed side by side, not replaced.
    [InlineData(ChangeType.ProgramInstalled, "Tool", "1.0", "Other", "1.1", null)]
    public void TheEarlierVersionIsFoundEvenBeforeThePeriod(ChangeType type, string oldName, string oldVersion, string newName, string newVersion, string? expected)
    {
        DiagnosticEvent Installed(DateTimeOffset at, string name, string version) =>
            Change(at, type, name) with { Change = new SystemChange(type, name, version, Minor: false) };

        var group = Assert.Single(ChangeTimeline.Build(
            [Installed(Now.AddDays(-40), oldName, oldVersion), Installed(Now.AddDays(-2), newName, newVersion)], Now.AddDays(-7), null));

        Assert.Equal(expected, group.EarlierVersion);
    }

    private static DiagnosticEvent Change(DateTimeOffset at, ChangeType type, string name, string provider = "MsiInstaller") =>
        new(provider, "System", 1, at, EventSeverity.Information, EventKind.SystemChange)
        {
            Subject = name,
            Change = new SystemChange(type, name, null, Minor: false),
        };
}
