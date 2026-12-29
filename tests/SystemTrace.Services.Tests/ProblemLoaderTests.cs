using System.Text.Json;
using SystemTrace.Core.Analysis;
using SystemTrace.Core.Models;
using SystemTrace.Core.Reporting;
using SystemTrace.Storage;

namespace SystemTrace.Services.Tests;

public sealed class ProblemLoaderTests : IDisposable
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Now;
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("systemtrace-problems-test-");
    private HistoryStore _store;

    public ProblemLoaderTests() => _store = HistoryStore.Open(Path.Combine(_folder.FullName, "history.db"));

    public void Dispose()
    {
        _store.Dispose();
        _folder.Delete(recursive: true);
    }

    [Fact]
    public void AnswersAreRememberedAndCanBeUndone()
    {
        Record(Now.AddHours(-1));
        var question = Assert.Single(Load().Questions);
        var drive = Assert.Single(Load().Problems);

        // "No, look into it" makes it count as a problem.
        ProblemLoader.SetNotNormal(_store, question.Id, true);
        Assert.Empty(Load().Questions);
        Assert.Equal(2, Load().Problems.Count);

        // Ignoring it removes it from both lists; undoing brings back "not normal" too.
        var undo = ProblemLoader.Settle(_store, question.Id, question.Keys, ResolutionKind.Ignored, Now);
        Assert.Empty(Load().Questions);
        Assert.Single(Load().Problems);
        Assert.Contains("GAME", Assert.Single(Load().Settled).Title, StringComparison.Ordinal);
        undo(_store);
        Assert.Equal(2, Load().Problems.Count);
        Assert.Empty(Load().Settled);

        // An answer replaces "not normal" for good: once it's removed, it's an open question again.
        ProblemLoader.Settle(_store, question.Id, question.Keys, ResolutionKind.Ignored, Now);
        Assert.All(question.Keys, k => Assert.True(_store.RemoveResolution(k)));
        Assert.Single(Load().Questions);

        // A fixed drive stays quiet until a later recording shows it again.
        ProblemLoader.Settle(_store, drive.Id, drive.Keys, ResolutionKind.Resolved, Now.AddMinutes(-30));
        Assert.DoesNotContain(Load().Problems, p => p.Id == drive.Id);
        Record(Now.AddMinutes(-10));
        Assert.NotNull(Assert.Single(Load().Problems, p => p.Id == drive.Id).CameBack);
    }

    [Fact]
    public void ARecordingMadeAfterDeletingAllDataIsNotMistakenForTheOldOne()
    {
        // Results are remembered per recording, and a new history starts counting at 1 again.
        Record(Now.AddDays(-3));
        var old = Assert.Single(Load().Problems);
        var path = _store.DatabasePath;
        _store.Dispose();
        HistoryStore.DeleteDatabase(path);
        _store = HistoryStore.Open(path);

        Record(Now.AddMinutes(-10));

        Assert.NotEqual(old.FoundIn, Assert.Single(Load().Problems).FoundIn); // Another day.
    }

    [Fact]
    public void ARecordingOutsideThePeriodIsLeftOut()
    {
        Record(Now.AddHours(-3));

        var review = Load(since: Now.AddHours(-1));

        Assert.Empty(review.Problems);
        Assert.Empty(review.Questions);
        Assert.NotNull(review.LastRecording);
    }

    [Theory]
    [InlineData("event:ServiceFailure|Service Control Manager|7031|Example", "The service Example stopped by itself")]
    [InlineData("crash:0x133/0x1", "Windows crash 0x133/0x1")]
    [InlineData("crash:ForcedPowerOff", "Forced power-off")]
    [InlineData("recording:slow-drive:0", "Disk 0 pausing")]
    [InlineData("something new", "something new")]
    public void EveryKeyHasReadableWords(string key, string expected) => Assert.Equal(expected, ProblemLoader.TitleFor(key));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheExportHidesPersonalDetailsOnlyWhenAsked(bool redact)
    {
        var problem = new Problem("x", $@"C:\Users\{Environment.UserName}\tool.exe", ProblemUrgency.LookFirst, "", "", [], "", [])
        {
            Crashes = [new CrashRow(Now, "What", null, "k", [], true) { Incident = new CrashIncident(CrashKind.KernelCrash, Now, null, null, [], []) }],
        };
        var path = await ProblemExporter.ExportAsync(_store, new ProblemReview([problem], []), null, null, Path.Combine(_folder.FullName, "p.json"), redact);

        using var json = JsonDocument.Parse(await File.ReadAllTextAsync(path));
        var written = json.RootElement.GetProperty("review").GetProperty("problems")[0];
        Assert.Equal($@"C:\Users\{(redact ? ReportRedactor.Placeholder : Environment.UserName)}\tool.exe", written.GetProperty("title").GetString());
        Assert.False(written.GetProperty("crashes")[0].TryGetProperty("incident", out _));
    }

    private ProblemReview Load(DateTimeOffset? since = null) =>
        ProblemLoader.Load(_store, new EventOverview(since, [], [], EventAnalyzer.Analyze([]), []), null);

    // Two minutes with a drive that pauses and a game using the graphics card.
    private void Record(DateTimeOffset start)
    {
        var session = _store.StartRecordingSession(start, TimeSpan.FromSeconds(1));
        _store.SaveSamples(session, Enumerable.Range(0, 120)
            .Select(i => new MetricSample(start.AddSeconds(i), new Dictionary<string, double> { [MetricNames.DiskLatency("0")] = i % 5 == 0 ? 500 : 1 })).ToList());
        _store.SaveProcessSamples(session, Enumerable.Range(0, 24)
            .Select(i => new ProcessSample(start.AddSeconds(i * 5), [new ProcessUsage("game", 1, 10, 1, null) { GpuPercent = 95 }])).ToList());
        _store.FinishRecordingSession(session, start.AddSeconds(120));
    }
}
