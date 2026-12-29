using SystemTrace.Core.Models;

namespace SystemTrace.Storage.Tests;

/// <summary>A history that can't be written to, as when its drive fails and the system switches it to read-only.</summary>
public sealed class ReadOnlyHistoryTests : IDisposable
{
    private static readonly DateTimeOffset Time = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("systemtrace-readonly-");

    private string DatabasePath => Path.Combine(_folder.FullName, "history #1.db"); // "#" means something in the addresses SQLite accepts.

    public ReadOnlyHistoryTests()
    {
        using (var store = HistoryStore.Open(DatabasePath))
        {
            store.AddNote(Time, "saved before it failed");
        }

        File.SetAttributes(DatabasePath, FileAttributes.ReadOnly);
    }

    public void Dispose()
    {
        if (File.Exists(DatabasePath))
        {
            File.SetAttributes(DatabasePath, FileAttributes.Normal);
        }

        _folder.Delete(recursive: true);
    }

    [Fact]
    public void WhatWasSavedCanStillBeRead()
    {
        using var store = HistoryStore.OpenForReading(DatabasePath);

        Assert.Equal("saved before it failed", Assert.Single(store.GetNotes()).Text);
        Assert.Contains(DatabasePath, store.NotSavedNotice, StringComparison.Ordinal);
    }

    [Fact]
    public void NewEventsAreShownButNeverReachTheFile()
    {
        var before = File.ReadAllBytes(DatabasePath);
        using (var store = HistoryStore.OpenToUpdate(DatabasePath))
        {
            Assert.Equal(1, store.ImportEvents([new DiagnosticEvent("kernel", "System", 0, Time, EventSeverity.Error, EventKind.DiskError) { RecordId = 1 }]));
            Assert.Single(store.GetEvents());
            Assert.NotNull(store.NotSavedNotice);
        }

        Assert.Equal(before, File.ReadAllBytes(DatabasePath));
    }

    [Fact]
    public void SavingSomethingStillFailsWithTheReason() =>
        Assert.Contains("Can't open the history", Assert.Throws<IOException>(() => HistoryStore.Open(DatabasePath)).Message, StringComparison.Ordinal);

    [Fact]
    public void AWritableHistoryIsUsedItself()
    {
        File.SetAttributes(DatabasePath, FileAttributes.Normal);
        using (var store = HistoryStore.OpenToUpdate(DatabasePath))
        {
            Assert.Null(store.NotSavedNotice);
            store.AddNote(Time, "second");
        }

        using var again = HistoryStore.OpenForReading(DatabasePath);
        Assert.Null(again.NotSavedNotice);
        Assert.Equal(2, again.GetNotes().Count);
    }

    [Fact]
    public void AFileThatIsNoHistoryIsNotShownAsAnEmptyOne()
    {
        File.SetAttributes(DatabasePath, FileAttributes.Normal);
        File.WriteAllText(DatabasePath, new string('x', 5000));
        File.SetAttributes(DatabasePath, FileAttributes.ReadOnly);

        Assert.Throws<IOException>(() => HistoryStore.OpenForReading(DatabasePath).Dispose());
    }
}
