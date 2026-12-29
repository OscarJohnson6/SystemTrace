using SystemTrace.Linux;

namespace SystemTrace.Linux.Tests;

public class ProcParsersTests
{
    // Captured from Raspberry Pi OS (bookworm).
    private const string PiOsRelease = """
        PRETTY_NAME="Debian GNU/Linux 12 (bookworm)"
        NAME="Debian GNU/Linux"
        VERSION_ID="12"
        VERSION="12 (bookworm)"
        VERSION_CODENAME=bookworm
        ID=debian
        HOME_URL="https://www.debian.org/"
        """;

    [Fact]
    public void OsReleaseStripsQuotesAndKeepsUnquotedValues()
    {
        var result = ProcParsers.ParseOsRelease(PiOsRelease);

        Assert.Equal("Debian GNU/Linux 12 (bookworm)", result["PRETTY_NAME"]);
        Assert.Equal("12", result["VERSION_ID"]);
        Assert.Equal("bookworm", result["VERSION_CODENAME"]);
    }

    [Fact]
    public void OsReleaseIgnoresCommentsBlankLinesAndMalformedLines()
    {
        var result = ProcParsers.ParseOsRelease("# comment\n\nNOT_A_PAIR\n=novalue\nID='ubuntu'\n");

        Assert.Single(result);
        Assert.Equal("ubuntu", result["ID"]);
    }

    [Fact]
    public void CpuModelReadsX86ModelName()
    {
        const string cpuinfo = """
            processor	: 0
            vendor_id	: AuthenticAMD
            model name	: AMD Ryzen 7 5800X 8-Core Processor
            processor	: 1
            model name	: AMD Ryzen 7 5800X 8-Core Processor
            """;

        Assert.Equal("AMD Ryzen 7 5800X 8-Core Processor", ProcParsers.ParseCpuModel(cpuinfo));
    }

    [Theory]
    [InlineData("0xd0b", "ARM Cortex-A76")]
    [InlineData("0xfff", null)] // A core SystemTrace doesn't know is unavailable, not guessed.
    public void ArmCpuIsNamedFromItsPartNumber(string part, string? expected)
    {
        // Raspberry Pi 5: the "Model" line is the board, not the CPU, so it must not be used.
        var cpuinfo = $"""
            processor	: 0
            BogoMIPS	: 108.00
            CPU implementer	: 0x41
            CPU part	: {part}

            Model		: Raspberry Pi 5 Model B Rev 1.0
            """;

        Assert.Equal(expected, ProcParsers.ParseCpuModel(cpuinfo));
    }

    [Fact]
    public void MemTotalConvertsKibToBytes()
    {
        const string meminfo = """
            MemTotal:        8245424 kB
            MemFree:         5120000 kB
            """;

        Assert.Equal(8245424UL * 1024, ProcParsers.ParseMemTotalBytes(meminfo));
    }

    [Theory]
    [InlineData("MemFree:  100 kB")]
    [InlineData("MemTotal:  garbage kB")]
    [InlineData("MemTotal:  100 MB")]
    public void MemTotalIsUnavailableWhenMissingOrMalformed(string meminfo)
    {
        Assert.Null(ProcParsers.ParseMemTotalBytes(meminfo));
    }

    [Fact]
    public void DmiDateIsMonthDayYear()
    {
        Assert.Equal(new DateOnly(2024, 11, 20), ProcParsers.ParseDmiDate("11/20/2024\n"));
        Assert.Null(ProcParsers.ParseDmiDate("2024-11-20"));
    }

    [Theory]
    [InlineData("Raspberry Pi 5 Model B Rev 1.0\0", "Raspberry Pi 5 Model B Rev 1.0")]
    [InlineData("\0", null)]
    [InlineData(null, null)]
    public void DeviceTreeStringsLoseTheirNulTerminator(string? raw, string? expected)
    {
        Assert.Equal(expected, ProcParsers.CleanDeviceTreeString(raw));
    }

    [Fact]
    public void ProcessorsAreCounted()
    {
        Assert.Equal(2, ProcParsers.CountProcessors("processor\t: 0\nmodel name\t: Sample\n\nprocessor\t: 1\nmodel name\t: Sample\n"));
        Assert.Null(ProcParsers.CountProcessors("Model\t: Sample board\n"));
    }
}
