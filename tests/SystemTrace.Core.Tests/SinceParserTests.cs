using SystemTrace.Core.Analysis;

namespace SystemTrace.Core.Tests;

public class SinceParserTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 24, 18, 0, 0, TimeSpan.FromHours(-6));

    [Theory]
    [InlineData("90m", 90)]
    [InlineData("24h", 24 * 60)]
    [InlineData("7d", 7 * 24 * 60)]
    [InlineData("7D", 7 * 24 * 60)]
    public void RelativeSpansCountBackFromNow(string text, int minutes)
    {
        Assert.True(SinceParser.TryParse(text, Now, out var since));
        Assert.Equal(Now.AddMinutes(-minutes), since);
    }

    [Fact]
    public void DateMeansLocalMidnight()
    {
        Assert.True(SinceParser.TryParse("2026-10-01", Now, out var since));
        Assert.Equal(new DateTimeOffset(2026, 10, 1, 0, 0, 0, Now.Offset), since);
    }

    [Fact]
    public void AllMeansNoLowerBound()
    {
        Assert.True(SinceParser.TryParse("all", Now, out var since));
        Assert.Null(since);
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("7")]
    [InlineData("7w")]
    [InlineData("0d")]
    [InlineData("-3d")]
    [InlineData("2026-13-01")]
    public void InvalidValuesAreRejected(string? text)
    {
        Assert.False(SinceParser.TryParse(text, Now, out _));
    }
}
