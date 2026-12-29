namespace SystemTrace.Services.Tests;

/// <summary>Uses a temporary folder as if it were the default history's; the real one is never touched.</summary>
public sealed class DataRemovalTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("systemtrace-removal-");

    public void Dispose() => _root.Delete(recursive: true);

    [Fact]
    public void DeletesOurFoldersNextToTheDefaultHistoryAndNothingElse()
    {
        var history = Path.Combine(_root.FullName, "history.db");
        AddFile("history.db");
        AddFile("dumps", "a.dmp");
        AddFile("debugger", "1.0", "cdb.exe");
        AddFile("symbols", "nt.pdb");
        AddFile("mine", "keep.txt");

        var deleted = DataRemoval.DeleteAll(history, defaultPath: history);

        Assert.Equal(4, deleted.Count);
        Assert.False(File.Exists(history));
        Assert.Equal(["mine"], _root.GetDirectories().Select(d => d.Name));
    }

    [Fact]
    public void LeavesFoldersNextToAnyOtherDatabaseAlone()
    {
        AddFile("dumps", "someone-elses.dmp");

        var deleted = DataRemoval.DeleteAll(
            Path.Combine(_root.FullName, "test.db"), defaultPath: Path.Combine(_root.FullName, "history.db"));

        Assert.Empty(deleted);
        Assert.True(File.Exists(Path.Combine(_root.FullName, "dumps", "someone-elses.dmp")));
    }

    private void AddFile(params string[] parts)
    {
        var path = Path.Combine([_root.FullName, .. parts]);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "x");
    }
}
