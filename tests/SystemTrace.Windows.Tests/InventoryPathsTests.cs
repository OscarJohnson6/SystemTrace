using SystemTrace.Windows.Inventory;

namespace SystemTrace.Windows.Tests;

public class InventoryPathsTests
{
    [Theory]
    [InlineData(@"\??\C:\WINDOWS\system32\drivers\IOMap64.sys", @"C:\WINDOWS\system32\drivers\IOMap64.sys")]
    [InlineData(@"\SystemRoot\System32\drivers\vmswitch.sys", @"C:\Windows\System32\drivers\vmswitch.sys")]
    [InlineData(@"system32\drivers\wd\KslD.sys", @"C:\Windows\system32\drivers\wd\KslD.sys")]
    [InlineData(@"C:\WINDOWS\system32\drivers\3ware.sys", @"C:\WINDOWS\system32\drivers\3ware.sys")]
    public void DriverPathsInAllTheirFormsBecomeFilePaths(string raw, string expected)
    {
        Assert.Equal(expected, InventoryPaths.ResolveDriver(raw, @"C:\Windows"));
    }

    [Theory]
    [InlineData("\"C:\\Program Files\\Corsair\\iCUE.exe\" --autorun", @"C:\Program Files\Corsair\iCUE.exe")]
    [InlineData(@"C:\WINDOWS\system32\svchost.exe -k netsvcs -p", @"C:\WINDOWS\system32\svchost.exe")]
    [InlineData(@"C:\Program Files\ASUS\Armoury Crate\ArmouryCrate.Service.exe", @"C:\Program Files\ASUS\Armoury Crate\ArmouryCrate.Service.exe")]
    public void TheProgramIsFoundInACommandLine(string command, string expected)
    {
        Assert.Equal(expected, InventoryPaths.ExecutableOf(command));
    }

    [Fact]
    public void DatesAreReadInTheFormatsWindowsUses()
    {
        Assert.Equal(new DateOnly(2026, 8, 20), InventoryPaths.ParseInstallDate("20260820"));
        Assert.Equal(new DateOnly(2026, 11, 12), InventoryPaths.ParseQuickFixDate("11/12/2026"));
        Assert.Null(InventoryPaths.ParseInstallDate("not a date"));
    }
}
