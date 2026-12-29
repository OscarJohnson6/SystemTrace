using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Text;
using SystemTrace.Windows.Dumps;

namespace SystemTrace.Windows.Tests;

/// <summary>Runs both sides of the copy over a real pipe, with ordinary folders in place of the administrator-only one.</summary>
[SupportedOSPlatform("windows")]
public sealed class DumpTransferTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("systemtrace-dumps-");

    private string Destination => Path.Combine(_root.FullName, "to");

    public void Dispose() => _root.Delete(recursive: true);

    [Fact]
    public async Task CopiesNewAndChangedDumpsAndLeavesTheRestAlone()
    {
        var source = _root.CreateSubdirectory("from");
        Directory.CreateDirectory(Destination);
        var big = new byte[300_000];
        new Random(1).NextBytes(big);
        var date = new DateTime(2026, 11, 27, 22, 51, 0, DateTimeKind.Utc);
        File.WriteAllBytes(Path.Combine(source.FullName, "new.dmp"), big);
        File.SetLastWriteTimeUtc(Path.Combine(source.FullName, "new.dmp"), date);
        File.WriteAllText(Path.Combine(source.FullName, "changed.dmp"), "longer now");
        File.WriteAllText(Path.Combine(source.FullName, "same.dmp"), "abc");
        File.WriteAllText(Path.Combine(source.FullName, "other.txt"), "not a dump");
        File.WriteAllText(Path.Combine(Destination, "changed.dmp"), "short");
        File.WriteAllText(Path.Combine(Destination, "same.dmp"), "xyz");

        var saved = await ReceiveFrom(pipe => DumpTransfer.Send(pipe, source));

        Assert.Equal(2, saved);
        Assert.Equal(big, File.ReadAllBytes(Path.Combine(Destination, "new.dmp")));
        Assert.Equal(date, File.GetLastWriteTimeUtc(Path.Combine(Destination, "new.dmp")));
        Assert.Equal("longer now", File.ReadAllText(Path.Combine(Destination, "changed.dmp")));
        Assert.Equal("xyz", File.ReadAllText(Path.Combine(Destination, "same.dmp"))); // Same size: not sent again.
        Assert.Equal(3, Directory.GetFiles(Destination).Length);
    }

    [Theory]
    [InlineData(@"..\escaped.dmp")]
    [InlineData(@"C:\Windows\escaped.dmp")]
    [InlineData("a/b.dmp")]
    [InlineData("a.dmp:hidden.dmp")]
    [InlineData("evil.exe")]
    public async Task RefusesNamesThatAreNotPlainDumpFiles(string name)
    {
        await Assert.ThrowsAsync<InvalidDataException>(() => ReceiveFrom(pipe => Offer(pipe, name, 3)));

        Assert.Empty(Directory.GetFiles(_root.FullName, "*", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(3, -1)]
    [InlineData(3, long.MaxValue)]
    public async Task RefusesImpossibleSizesAndDates(long length, long ticks)
    {
        await Assert.ThrowsAsync<InvalidDataException>(() => ReceiveFrom(pipe => Offer(pipe, "a.dmp", length, ticks)));

        Assert.Empty(Directory.GetFiles(Destination));
    }

    [Fact]
    public async Task ADumpCutOffHalfwayIsNotKept()
    {
        await Assert.ThrowsAnyAsync<IOException>(() => ReceiveFrom(pipe =>
        {
            Offer(pipe, "cut.dmp", 1000);
            Assert.Equal(1, pipe.ReadByte()); // "Yes, send it."
            pipe.Write(new byte[10]);
        }));

        Assert.Empty(Directory.GetFiles(Destination));
    }

    [Fact]
    public void ASecondPipeWithTheSameNameIsRefused()
    {
        var name = Guid.NewGuid().ToString("N");
        using var first = DumpCopier.CreatePipe(name);

        Assert.ThrowsAny<Exception>(() => DumpCopier.CreatePipe(name).Dispose());
    }

    [Theory]
    [InlineData(@"C:\Windows\System32")]
    [InlineData("not-a-pipe-we-made")]
    public void TheHelperRefusesAnythingButAGeneratedPipeName(string argument) =>
        Assert.Equal(2, DumpCopier.RunElevatedHelper(argument));

    private static void Offer(Stream pipe, string name, long length, long? ticks = null)
    {
        using var writer = new BinaryWriter(pipe, Encoding.UTF8, leaveOpen: true);
        writer.Write(name);
        writer.Write(length);
        writer.Write(ticks ?? DateTime.UtcNow.Ticks);
    }

    private async Task<int> ReceiveFrom(Action<Stream> sender)
    {
        var name = Guid.NewGuid().ToString("N");
        using var server = DumpCopier.CreatePipe(name);
        var sending = Task.Run(() =>
        {
            using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut);
            client.Connect(5000);
            sender(client);
        });
        await server.WaitForConnectionAsync();
        try
        {
            return await Task.Run(() => DumpTransfer.Receive(server, Destination));
        }
        finally
        {
            server.Dispose();
            await sending.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }
}
