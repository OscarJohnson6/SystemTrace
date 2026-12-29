using SystemTrace.Windows.Configuration;

namespace SystemTrace.Windows.Tests;

public class WmiValuesTests
{
    [Theory]
    [InlineData("32.0.16.2101", "621.01")]
    [InlineData("32.0.15.6094", "560.94")]
    [InlineData("31.0.15.0017", "500.17")]
    [InlineData("not.a.version", null)]
    [InlineData("32.0.1x.6094", null)]
    [InlineData("32.0.15.60x4", null)]
    [InlineData(null, null)]
    public void NvidiaVersionIsTheLastFiveDigits(string? windowsVersion, string? expected)
    {
        Assert.Equal(expected, WmiValues.NvidiaVersionFromWindowsVersion(windowsVersion));
    }

    [Fact]
    public void CimDateKeepsOnlyTheDate()
    {
        Assert.Equal(new DateOnly(2024, 11, 20), WmiValues.ParseCimDate("20241120000000.000000+000"));
        Assert.Null(WmiValues.ParseCimDate("garbage"));
    }

    [Fact]
    public void DiskLetterLinkReadsDiskNumberAndLetterFromWmiObjectPaths()
    {
        var link = WmiValues.ParseDiskLetterLink(
            @"\\DESKTOP\root\cimv2:Win32_DiskPartition.DeviceID=""Disk #1, Partition #0""",
            @"\\DESKTOP\root\cimv2:Win32_LogicalDisk.DeviceID=""D:""");

        Assert.Equal((1, "D:"), link);
        Assert.Null(WmiValues.ParseDiskLetterLink("garbage", @"Win32_LogicalDisk.DeviceID=""D:"""));
    }

    [Theory]
    [InlineData("00000000", null)]
    [InlineData("  Unknown ", null)]
    [InlineData("", null)]
    [InlineData("A1B2C3D4", "A1B2C3D4")]
    public void PlaceholderSerialNumbersAreNotReported(string raw, string? expected)
    {
        Assert.Equal(expected, WmiValues.CleanSerial(raw));
    }

    [Fact]
    public void RegistryMemorySizeAcceptsQwordAndRawBytes()
    {
        const ulong eightGiB = 8UL * 1024 * 1024 * 1024;

        Assert.Equal(eightGiB, WmiValues.RegistryMemorySize((long)eightGiB));
        Assert.Equal(eightGiB, WmiValues.RegistryMemorySize(BitConverter.GetBytes(eightGiB)));
        Assert.Null(WmiValues.RegistryMemorySize("not a size"));
        Assert.Null(WmiValues.RegistryMemorySize(0L));
    }

    [Fact]
    public void KnownMemoryTypesAreNamedAndUnknownAreUnavailable()
    {
        Assert.Equal("DDR4", WmiValues.MemoryTypeName(26));
        Assert.Null(WmiValues.MemoryTypeName(0));
    }
}
