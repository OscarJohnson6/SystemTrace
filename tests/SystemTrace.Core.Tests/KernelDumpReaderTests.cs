using System.Buffers.Binary;
using System.Text;
using SystemTrace.Core.Analysis;

namespace SystemTrace.Core.Tests;

public class KernelDumpReaderTests
{
    private static readonly DateTimeOffset CrashTime = new(2026, 11, 24, 23, 11, 52, TimeSpan.Zero);

    [Fact]
    public void ReadsTheStopCodeBuildAndCrashTimeFromTheHeader()
    {
        var info = KernelDumpReader.Read(new MemoryStream(SmallDump(["ntoskrnl.exe"])));

        Assert.Equal(0x7Eu, info.BugCheck.Code);
        Assert.Equal(0xFFFFFFFFC0000005, info.BugCheck.Parameter1);
        Assert.Equal(0xFFFFF8063D6A9B29, info.BugCheck.Parameter2);
        Assert.Equal(26300u, info.BuildNumber);
        Assert.Equal("x64", info.Machine);
        Assert.Equal(20u, info.Processors);
        Assert.Equal("Small memory dump (minidump)", info.DumpTypeName);
        Assert.Equal(CrashTime, info.CrashTime);
    }

    [Fact]
    public void ListsTheDriverNamesInASmallDumpsStringPool()
    {
        var info = KernelDumpReader.Read(new MemoryStream(SmallDump(["ntoskrnl.exe", "hal.dll", "nvlddmkm.sys", "hal.dll"])));

        Assert.Equal(["ntoskrnl.exe", "hal.dll", "nvlddmkm.sys"], info.LoadedDrivers);
    }

    [Fact]
    public void AStringPoolPointingOutsideTheFileIsIgnoredRatherThanTrusted()
    {
        var bytes = SmallDump(["ntoskrnl.exe"]);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(KernelDumpReader.HeaderSize + 0x38), 0x7FFFFFFF);

        Assert.Empty(KernelDumpReader.Read(new MemoryStream(bytes)).LoadedDrivers);
    }

    [Fact]
    public void ApplicationDumpsAndTruncatedFilesAreRejectedWithAReason()
    {
        var user = new byte[KernelDumpReader.HeaderSize];
        "MDMP"u8.CopyTo(user);

        Assert.Contains("application", Assert.Throws<FormatException>(() => KernelDumpReader.Read(new MemoryStream(user))).Message, StringComparison.Ordinal);
        Assert.Contains("incomplete", Assert.Throws<FormatException>(() => KernelDumpReader.Read(new MemoryStream(new byte[100]))).Message, StringComparison.Ordinal);
    }

    // A minimal DUMP_HEADER64 followed by a TRIAGE_DUMP64 whose string pool holds the given names.
    private static byte[] SmallDump(IReadOnlyList<string> drivers)
    {
        var pool = new MemoryStream();
        foreach (var driver in drivers)
        {
            var length = new byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(length, (uint)driver.Length);
            pool.Write(length);
            pool.Write(Encoding.Unicode.GetBytes(driver + "\0"));
            pool.Write(new byte[(8 - (pool.Length % 8)) % 8]); // Padding between entries, as alignment would leave.
        }

        var poolOffset = KernelDumpReader.HeaderSize + 0x1000;
        var bytes = new byte[poolOffset + pool.Length];
        var span = bytes.AsSpan();
        "PAGEDU64"u8.CopyTo(span);
        BinaryPrimitives.WriteUInt32LittleEndian(span[0x08..], 15);
        BinaryPrimitives.WriteUInt32LittleEndian(span[0x0C..], 26300);
        BinaryPrimitives.WriteUInt32LittleEndian(span[0x30..], 0x8664);
        BinaryPrimitives.WriteUInt32LittleEndian(span[0x34..], 20);
        BinaryPrimitives.WriteUInt32LittleEndian(span[0x38..], 0x7E);
        BinaryPrimitives.WriteUInt64LittleEndian(span[0x40..], 0xFFFFFFFFC0000005);
        BinaryPrimitives.WriteUInt64LittleEndian(span[0x48..], 0xFFFFF8063D6A9B29);
        BinaryPrimitives.WriteUInt32LittleEndian(span[0xF98..], 4);
        BinaryPrimitives.WriteInt64LittleEndian(span[0xFA8..], CrashTime.ToFileTime());

        BinaryPrimitives.WriteUInt32LittleEndian(span[(KernelDumpReader.HeaderSize + 0x38)..], (uint)poolOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(span[(KernelDumpReader.HeaderSize + 0x3C)..], (uint)pool.Length);
        pool.ToArray().CopyTo(bytes, poolOffset);
        return bytes;
    }
}
