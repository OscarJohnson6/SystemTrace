using SystemTrace.Core.Analysis;
using SystemTrace.Core.Models;

namespace SystemTrace.Core.Tests;

public class EventBreakdownTests
{
    private static readonly DateTimeOffset Day = new(2026, 12, 1, 0, 0, 0, TimeSpan.FromHours(-6));

    [Fact]
    public void ABarSplitsIntoDistinctEventsMostFrequentFirstWithinItsPeriodOnly()
    {
        const string RootPort = @"PCI\VEN_8086&DEV_1234";
        var events = Enumerable.Range(0, 5).Select(i => Event(Day.AddHours(i * 4), EventKind.HardwareError, "Microsoft-Windows-WHEA-Logger", 17, RootPort))
            .Append(Event(Day.AddHours(3), EventKind.ApplicationCrash, "Application Error", 1000, "llama-server.exe"))
            .Append(Event(Day.AddDays(1), EventKind.HardwareError, "Microsoft-Windows-WHEA-Logger", 17, RootPort)) // Next day: another bar.
            .Append(Event(Day.AddHours(5), EventKind.SystemChange, "Service Control Manager", 7045, "IOMap"));       // Not a charted kind.

        var rows = EventBreakdown.Build(events, Day, Day.AddDays(1), EventAnalyzer.RecurringKinds);

        Assert.Equal(2, rows.Count);
        Assert.Equal((5, RootPort, 17), (rows[0].Count, rows[0].Subject, rows[0].EventId));
        Assert.Equal(Day, rows[0].First);
        Assert.Equal(Day.AddHours(16), rows[0].Last);
        Assert.Equal("llama-server.exe", rows[1].Subject);
    }

    private static DiagnosticEvent Event(DateTimeOffset at, EventKind kind, string provider, int id, string subject) =>
        new(provider, "System", id, at, EventSeverity.Error, kind) { Subject = subject };
}
