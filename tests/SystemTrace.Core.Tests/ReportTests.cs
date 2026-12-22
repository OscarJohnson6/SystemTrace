using System.Text.Json;
using SystemTrace.Core.Analysis;
using SystemTrace.Core.Models;
using SystemTrace.Core.Reporting;

namespace SystemTrace.Core.Tests;

public class ReportTests
{
    private static readonly DateTimeOffset Boot = new(2026, 11, 24, 17, 12, 0, TimeSpan.FromHours(-6));

    [Fact]
    public void CrashIdsAreChronologicalAndSignaturesReferenceThem()
    {
        var older = new BugCheck(0x1A, 0x41792, 1, 0, 0);
        var newer = new BugCheck(0x1A, 0x41792, 2, 0, 0);
        var report = Build(
        [
            Crash(Boot, newer),
            Crash(Boot.AddDays(-30), older),
            new DiagnosticEvent("Kernel-Power", "System", 41, Boot.AddDays(-10), EventSeverity.Critical, EventKind.UnexpectedShutdown),
        ]);

        Assert.Equal(["CRASH-001", "CRASH-002", "CRASH-003"], report.Crashes.Select(c => c.Id));
        Assert.Equal(older, report.Crashes[0].BugCheck);

        var signature = Assert.Single(report.CrashSignatures);
        Assert.Equal(["CRASH-001", "CRASH-003"], signature.CrashIds);
    }

    [Fact]
    public void EvidenceKeepsTheOriginalRecord()
    {
        var record = Crash(Boot, new BugCheck(0x133, 0, 0x500, 0x500, 0)) with
        {
            RecordId = 4242,
            Message = "The computer has rebooted from a bugcheck.",
            Data = new Dictionary<string, string> { ["param1"] = "0x00000133 (...)" },
        };

        var evidence = Assert.Single(Assert.Single(Build([record]).Crashes).Evidence);

        Assert.Equal(4242, evidence.RecordId);
        Assert.Equal("The computer has rebooted from a bugcheck.", evidence.Message);
        Assert.Equal("0x00000133 (...)", evidence.Data["param1"]);
    }

    [Fact]
    public void EveryCrashKindIsDefinedForTheReader()
    {
        foreach (var kind in Enum.GetNames<CrashKind>())
        {
            Assert.True(ReportBuilder.Definitions.ContainsKey(kind), $"Missing definition for {kind}");
        }
    }

    [Fact]
    public void BugCheckSerializesAsHexStringsAndRoundTrips()
    {
        var bugCheck = new BugCheck(0x1A, 0x41792, 0xFFFF83811116D1D0, 0x1000000000, 0);

        var json = JsonSerializer.Serialize(bugCheck);

        Assert.Contains("\"code\":\"0x1A\"", json, StringComparison.Ordinal);
        Assert.Contains("\"signature\":\"0x1A/0x41792\"", json, StringComparison.Ordinal);
        Assert.Contains("\"0xFFFF83811116D1D0\"", json, StringComparison.Ordinal);
        Assert.Equal(bugCheck, JsonSerializer.Deserialize<BugCheck>(json));
    }

    [Fact]
    public void RedactorReplacesNamesInsideEscapedPaths()
    {
        const string json = """{"path":"C:\\Users\\Oscar\\AppData\\x.dmp","machine":"DESKTOP-ABC1234"}""";

        var redacted = ReportRedactor.Redact(json, ["oscar", "DESKTOP-ABC1234"]);

        Assert.Equal("""{"path":"C:\\Users\\[redacted]\\AppData\\x.dmp","machine":"[redacted]"}""", redacted);
    }

    [Fact]
    public void RedactorLeavesNamesThatArePartOfOtherWords()
    {
        Assert.Equal("Oscarson and [redacted]", ReportRedactor.Redact("Oscarson and Oscar", ["Oscar"]));
    }

    [Fact]
    public void RedactorFindsNamesAfterJsonEscapesButNotInsideFolderNames()
    {
        Assert.Equal(@"User:\n[redacted]", ReportRedactor.Redact(@"User:\nOscar", ["Oscar"]));
        Assert.Equal(@"C:\\nOscar", ReportRedactor.Redact(@"C:\\nOscar", ["Oscar"]));
    }

    [Fact]
    public void RedactorIgnoresNamesTooShortToMatchSafely()
    {
        Assert.Equal("a b ab", ReportRedactor.Redact("a b ab", ["ab", null, ""]));
    }

    private static DiagnosticReport Build(IEnumerable<DiagnosticEvent> events)
    {
        var list = events.ToList();
        var system = new SystemInfo(
            "PC", null, new OperatingSystemInfo("Windows", null, null, "10.0", "X64"), new CpuInfo(null, 1), new MemoryInfo(null), Boot);
        var configuration = new ConfigurationSnapshot(system, null, [], []);
        var collection = new EventCollectionResult(null, list, []);

        var analysis = EventAnalyzer.Analyze(list);
        var findings = FindingReview.Review(analysis, list, new Dictionary<string, FindingResolution>());
        return ReportBuilder.Build(configuration, collection, analysis, findings, [], "test", Boot, redacted: false);
    }

    private static DiagnosticEvent Crash(DateTimeOffset time, BugCheck bugCheck) =>
        new("WER-SystemErrorReporting", "System", 1001, time, EventSeverity.Error, EventKind.BugCheckReport) { BugCheck = bugCheck };
}
