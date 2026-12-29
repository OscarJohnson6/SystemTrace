using System.IO.Compression;
using SystemTrace.Core.Models;
using SystemTrace.Linux.Events;

namespace SystemTrace.Linux.Tests;

public sealed class DpkgLogTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("systemtrace-dpkg-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void AnUpdateKeepsBothVersions()
    {
        var change = DpkgLog.Parse("2026-11-08 16:42:31 upgrade fio:arm64 3.38-1 3.39-1")!.Change!;

        Assert.Equal((ChangeType.ProgramInstalled, "fio", "3.39-1", "3.38-1"), (change.Type, change.Name, change.Version, change.PreviousVersion));
    }

    [Fact]
    public void SomethingNewHasNoEarlierVersion() =>
        Assert.Null(DpkgLog.Parse("2026-11-08 16:42:31 install fio:arm64 <none> 3.39-1")!.Change!.PreviousVersion);

    [Fact]
    public void ARemovalNamesWhatWasRemoved()
    {
        var change = DpkgLog.Parse("2026-11-08 16:42:31 remove fio:arm64 3.39-1 <none>")!.Change!;

        Assert.Equal((ChangeType.ProgramRemoved, "3.39-1"), (change.Type, change.Version));
    }

    [Theory]
    [InlineData("linux-image-6.12.1+rpt-rpi-2712", ChangeType.DriverUpdate, false)]
    [InlineData("libgl1-mesa-dri", ChangeType.DriverUpdate, false)] // A graphics driver, although it's named like a library.
    [InlineData("librbd1", ChangeType.ProgramInstalled, true)]
    [InlineData("fio", ChangeType.ProgramInstalled, false)]
    public void DriversStandOutAndPartsAreRoutine(string package, ChangeType type, bool minor)
    {
        var change = DpkgLog.Parse($"2026-11-08 16:42:31 install {package}:arm64 <none> 1.0")!.Change!;

        Assert.Equal((type, minor), (change.Type, change.Minor));
    }

    [Theory]
    [InlineData("2026-11-08 16:42:31 status installed fio:arm64 3.39-1")]
    [InlineData("2026-11-08 16:42:31 startup archives unpack")]
    [InlineData("2026-11-08 16:42:31 install fio:arm64")]
    [InlineData("not a date at all install fio <none> 1")]
    public void OtherLinesAreLeftOut(string line) => Assert.Null(DpkgLog.Parse(line));

    [Fact]
    public void OlderCompressedPartsAreReadToo()
    {
        File.WriteAllText(Path.Combine(_folder, "dpkg.log"), "2026-11-08 16:00:00 install new:all <none> 1\n");
        using (var gzip = new StreamWriter(new GZipStream(File.Create(Path.Combine(_folder, "dpkg.log.2.gz")), CompressionLevel.Fastest)))
        {
            gzip.Write("2026-09-01 10:00:00 startup archives unpack\n2026-10-08 16:00:00 install old:all <none> 1\n");
        }

        var events = new List<DiagnosticEvent>();
        var all = DpkgLog.Read(_folder, null, events);
        var recent = new List<DiagnosticEvent>();
        DpkgLog.Read(_folder, new DateTimeOffset(new DateTime(2026, 11, 1)), recent);

        Assert.Equal(["new", "old"], events.Select(e => e.Subject).Order());
        Assert.Equal(new DateTime(2026, 9, 1, 10, 0, 0), all.OldestRecord!.Value.DateTime); // Any record shows how far back the log goes.
        Assert.Equal("new", Assert.Single(recent).Subject);
    }

    [Fact]
    public void ALineKeepsItsIdentityWhenTheLogIsRotated()
    {
        const string Line = "2026-11-08 16:42:31 install fio:arm64 <none> 3.39-1";

        Assert.Equal(DpkgLog.Parse(Line)!.RecordId, DpkgLog.Parse(Line)!.RecordId);
        Assert.NotEqual(DpkgLog.Parse(Line)!.RecordId, DpkgLog.Parse(Line.Replace("fio", "fib", StringComparison.Ordinal))!.RecordId);
    }

    [Fact]
    public void NoLogIsSaidRatherThanNoChanges() =>
        Assert.Equal(EventSourceStatus.NotFound, DpkgLog.Read(_folder, null, []).Status);
}
