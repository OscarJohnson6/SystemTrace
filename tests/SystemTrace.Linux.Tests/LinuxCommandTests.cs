namespace SystemTrace.Linux.Tests;

public class LinuxCommandTests
{
    // Any program that prints will do, so this also runs on Windows.
    private static (string Program, string[] Arguments) Shell(string windows, string linux) =>
        OperatingSystem.IsWindows() ? ("cmd", ["/c", windows]) : ("sh", ["-c", linux]);

    [Fact]
    public async Task FollowingReportsEachLineWhileTheProgramStillRuns()
    {
        var (program, arguments) = Shell("echo one& echo two& ping -n 30 127.0.0.1 >nul", "echo one; echo two; exec sleep 30");
        using var lines = new SemaphoreSlim(0);

        using var follower = LinuxCommand.Follow(program, arguments, () => lines.Release());

        Assert.True(await lines.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.True(await lines.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.False(await lines.WaitAsync(200)); // The end of a line, or nothing at all, isn't a line.
    }

    [Fact]
    public async Task StoppingAfterTheProgramEndedIsFine()
    {
        var (program, arguments) = Shell("exit 0", "exit 0");
        var follower = LinuxCommand.Follow(program, arguments, () => { });
        await Task.Delay(300);
        follower.Dispose();
    }
}
