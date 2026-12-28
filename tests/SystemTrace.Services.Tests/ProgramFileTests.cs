namespace SystemTrace.Services.Tests;

public sealed class ProgramFileTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("systemtrace-program-").FullName;

    private string Program => Path.Combine(_folder, "app.exe");

    public ProgramFileTests() => File.WriteAllText(Program, "program");

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void AKeptFileCannotBeMovedButCanStillBeRead()
    {
        if (!OperatingSystem.IsWindows())
        {
            return; // Only Windows ties a file's name to who has it open.
        }

        var moved = Path.Combine(_folder, "moved.exe");
        using (Assert.IsType<IDisposable>(ProgramFile.KeepInPlace(Program), exactMatch: false))
        {
            Assert.Throws<IOException>(() => File.Move(Program, moved));
            Assert.Equal("program", File.ReadAllText(Program));
        }

        File.Move(Program, moved);
        Assert.True(File.Exists(moved));
    }

    [Fact]
    public void AMissingFileIsNotAnError() => Assert.Null(ProgramFile.KeepInPlace(Path.Combine(_folder, "missing.exe")));

    [Fact]
    public void AnErrorIsNeverBlankAndNamesAMovedProgram()
    {
        Assert.Equal("disk full", ProgramFile.Describe(new IOException("disk full"), Program));
        Assert.Equal("IOException", ProgramFile.Describe(new IOException(" "), Program));
        Assert.StartsWith("gone.exe was moved or deleted", ProgramFile.Describe(new IOException("x"), Path.Combine(_folder, "gone.exe")), StringComparison.Ordinal);
    }
}
