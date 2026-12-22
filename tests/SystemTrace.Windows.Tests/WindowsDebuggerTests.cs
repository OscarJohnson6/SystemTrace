using System.Runtime.Versioning;
using SystemTrace.Windows.Dumps;

namespace SystemTrace.Windows.Tests;

[SupportedOSPlatform("windows")]
public class WindowsDebuggerTests
{
    [Fact]
    public void PcWithoutWinDbgHasNone()
    {
        Assert.Null(WindowsDebugger.NewestWinDbg(["Microsoft.WindowsTerminal_1.24.0.0_x64__8wekyb3d8bbwe"]));
        Assert.Null(WindowsDebugger.NewestWinDbg([]));
    }

    [Fact]
    public void NewestVersionWinsByNumberNotByText()
    {
        var newest = WindowsDebugger.NewestWinDbg(
            ["Microsoft.WinDbg_1.900.1.0_x64__8wekyb3d8bbwe", "Microsoft.WinDbg_1.2611.4001.0_x64__8wekyb3d8bbwe"]);

        Assert.Equal(new Version(1, 2611, 4001, 0), newest?.Version);
    }
}
