using SystemTrace.Windows.Configuration;

namespace SystemTrace.Windows.Tests;

public class WmiValuesTests
{
    [Theory]
    [InlineData("32.0.16.2101", "621.01")]
    [InlineData("32.0.15.6094", "560.94")]
    [InlineData("31.0.15.0017", "500.17")]
    [InlineData("not.a.version", null)]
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
    public void KnownMemoryTypesAreNamedAndUnknownAreUnavailable()
    {
        Assert.Equal("DDR4", WmiValues.MemoryTypeName(26));
        Assert.Null(WmiValues.MemoryTypeName(0));
    }
}
