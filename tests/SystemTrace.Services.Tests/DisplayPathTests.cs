namespace SystemTrace.Services.Tests;

public class DisplayPathTests
{
    [Theory]
    [InlineData(@"C:\Users\someone\AppData\Local\SystemTrace\history.db", @"%LOCALAPPDATA%\SystemTrace\history.db")]
    [InlineData(@"D:\test\history.db", @"D:\test\history.db")]
    [InlineData(@"C:\Users\someone\AppData\LocalLow\history.db", @"C:\Users\someone\AppData\LocalLow\history.db")] // Only starts alike.
    [InlineData("test.db", "test.db")]
    public void AccountNameIsLeftOutOfPathsInLocalAppData(string path, string shown)
    {
        Assert.Equal(shown, DisplayPath.Shorten(path, @"C:\Users\someone\AppData\Local", "%LOCALAPPDATA%"));
    }
}
