using SystemTrace.Core.Models;

namespace SystemTrace.Core.Tests;

public class SmbiosTextTests
{
    [Theory]
    [InlineData("System Product Name")]
    [InlineData("  To Be Filled By O.E.M.  ")]
    [InlineData("default string")]
    [InlineData("")]
    [InlineData(null)]
    public void PlaceholdersAndEmptyValuesAreUnavailable(string? value)
    {
        Assert.Null(SmbiosText.Clean(value));
    }

    [Fact]
    public void UsesSystemProductWhenItIsReal()
    {
        Assert.Equal("Dell Inc. XPS 15 9520", SmbiosText.DescribeHardware("Dell Inc.", "XPS 15 9520", "Dell Inc.", "0RH1JY"));
    }

    [Fact]
    public void FallsBackToMotherboardWhenSystemProductIsPlaceholder()
    {
        // Typical custom-built PC: ASUS leaves the system fields as template text.
        var result = SmbiosText.DescribeHardware(
            "System manufacturer", "System Product Name", "ASUSTeK COMPUTER INC.", "ROG STRIX B550-F GAMING");

        Assert.Equal("ASUSTeK COMPUTER INC. ROG STRIX B550-F GAMING", result);
    }

    [Fact]
    public void ReturnsNullWhenNothingUsefulIsReported()
    {
        Assert.Null(SmbiosText.DescribeHardware("Default string", "Default string", null, null));
    }
}
