using SystemTrace.Core.Models;
using SystemTrace.Windows.Events;

namespace SystemTrace.Windows.Tests;

public class WindowsEventInterpreterTests
{
    private static readonly DateTimeOffset Time = new(2026, 11, 24, 17, 12, 0, TimeSpan.FromHours(-6));

    [Fact]
    public void KernelPowerStopCodeIsDecimalAndParametersAreHex()
    {
        var result = Interpret("Microsoft-Windows-Kernel-Power", "System", 41, new()
        {
            ["BugcheckCode"] = "26",
            ["BugcheckParameter1"] = "0x41792",
            ["BugcheckParameter2"] = "0xffff83811116d1d0",
            ["BugcheckParameter3"] = "0x1000000000",
            ["BugcheckParameter4"] = "0x0",
            ["PowerButtonTimestamp"] = "0",
        });

        Assert.Equal(new BugCheck(0x1A, 0x41792, 0xFFFF83811116D1D0, 0x1000000000, 0), result!.BugCheck);
        Assert.False(result.PowerButtonPressed);
    }

    [Fact]
    public void KernelPowerWithZeroStopCodeHasNoBugCheck()
    {
        var result = Interpret("Microsoft-Windows-Kernel-Power", "System", 41, new()
        {
            ["BugcheckCode"] = "0",
            ["PowerButtonTimestamp"] = "134081234567890000",
        });

        Assert.Null(result!.BugCheck);
        Assert.True(result.PowerButtonPressed);
    }

    [Fact]
    public void BugCheckReportParsesStopCodeTextAndDumpPath()
    {
        var result = Interpret("Microsoft-Windows-WER-SystemErrorReporting", "System", 1001, new()
        {
            ["param1"] = "0x00000133 (0x0000000000000000, 0x0000000000000500, 0x0000000000000500, 0xfffff8077f3c63c8)",
            ["param2"] = @"C:\WINDOWS\Minidump\111526-11781-01.dmp",
            ["param3"] = "a1b2c3",
        });

        Assert.Equal(EventKind.BugCheckReport, result!.Kind);
        Assert.Equal(new BugCheck(0x133, 0, 0x500, 0x500, 0xFFFFF8077F3C63C8), result.BugCheck);
        Assert.Equal(@"C:\WINDOWS\Minidump\111526-11781-01.dmp", result.FilePath);
    }

    [Fact]
    public void SameEventIdFromAnotherProviderIsNotCollected()
    {
        // Application-channel "Windows Error Reporting" 1001 is an ordinary fault bucket, not a bugcheck.
        Assert.Null(Interpret("Windows Error Reporting", "Application", 1001, []));
    }

    [Theory]
    [InlineData("RdClientAutoTrace-14980", "RdClientAutoTrace-*")]
    [InlineData("PerfDiag Logger", "PerfDiag Logger")]
    [InlineData("dc3a3596-71e1-45a3-b2ea-39ad5322fe51", "dc3a3596-71e1-45a3-b2ea-39ad5322fe51")]
    public void TracingSessionProcessIdSuffixIsNormalized(string raw, string expected)
    {
        var result = Interpret("Microsoft-Windows-Kernel-EventTracing", WindowsEventCatalog.KernelEventTracingChannel, 2, new() { ["SessionName"] = raw });

        Assert.Equal(expected, result!.Subject);
        Assert.Equal(raw, result.Data["SessionName"]);
    }

    [Fact]
    public void ShutdownRequestRecordsProcessAndReasonWithoutMachineName()
    {
        // Field values as recorded on a real system.
        var result = Interpret("User32", "System", 1074, new()
        {
            ["param1"] = @"C:\WINDOWS\SystemApps\Microsoft.Windows.StartMenuExperienceHost_cw5n1h2txyewy\StartMenuExperienceHost.exe (DESKTOP-ABC1234)",
            ["param3"] = "Other (Unplanned)",
            ["param5"] = "restart",
        });

        Assert.Equal(@"C:\WINDOWS\SystemApps\Microsoft.Windows.StartMenuExperienceHost_cw5n1h2txyewy\StartMenuExperienceHost.exe", result!.Subject);
        Assert.Equal("restart: Other (Unplanned)", result.Detail);
    }

    [Fact]
    public void PcieHardwareErrorNamesTheReportingDevice()
    {
        var result = Interpret("Microsoft-Windows-WHEA-Logger", "System", 17, new()
        {
            ["ErrorSource"] = "4",
            ["PrimaryDeviceName"] = @"PCI\VEN_8086&DEV_1234&SUBSYS_00000000&REV_F0",
            ["SecondaryDeviceName"] = "",
        });

        Assert.Equal(@"PCI\VEN_8086&DEV_1234&SUBSYS_00000000&REV_F0", result!.Subject);
    }

    [Fact]
    public void FailedMemoryTestReportsItsBadPages()
    {
        // Field values from a real 1102 (both 32 GB modules installed, one faulty).
        var result = Interpret("Microsoft-Windows-MemoryDiagnostics-Results", "System", 1102, new()
        {
            ["LaunchType"] = "Manual",
            ["CompletionType"] = "Fail",
            ["MemorySize"] = "65418",
            ["TestCount"] = "12",
            ["NumBadPages"] = "1",
        });

        Assert.Equal(new HardwareTestResult("Windows Memory Diagnostic", TestOutcome.Failed, 1, "12 passes over 63.9 GiB, 1 bad page"), result!.Test);
        Assert.True(result.Test!.FoundErrors);
    }

    [Fact]
    public void AbortedTestThatAlreadyFoundErrorsStillCountsAsFindingErrors()
    {
        var result = Interpret("Microsoft-Windows-MemoryDiagnostics-Results", "System", 1103, new()
        {
            ["CompletionType"] = "Aborted",
            ["MemorySize"] = "32650",
            ["TestCount"] = "4",
            ["NumBadPages"] = "1",
        });

        Assert.Equal(TestOutcome.Aborted, result!.Test!.Outcome);
        Assert.True(result.Test.FoundErrors);
    }

    [Fact]
    public void PassedMemoryTestFoundNoErrors()
    {
        var result = Interpret("Microsoft-Windows-MemoryDiagnostics-Results", "System", 1101, new()
        {
            ["CompletionType"] = "Pass",
            ["MemorySize"] = "32650",
            ["TestCount"] = "12",
            ["NumBadPages"] = "0",
        });

        Assert.Equal(TestOutcome.Passed, result!.Test!.Outcome);
        Assert.False(result.Test.FoundErrors);
        Assert.Equal("12 passes over 31.9 GiB, 0 bad pages", result.Test.Summary);
    }

    [Fact]
    public void UserDataFieldsAreParsedFromTheEventXml()
    {
        var data = EventXml.ParseData("""
            <Event xmlns="http://schemas.microsoft.com/win/2004/08/events/event">
              <System><EventID>1101</EventID></System>
              <UserData><Results xmlns="http://manifests.microsoft.com/win/2005/08/windows/Reliability/Postboot/Events">
                <LaunchType>Manual</LaunchType><CompletionType>Pass</CompletionType><NumBadPages>0</NumBadPages>
              </Results></UserData>
            </Event>
            """);

        Assert.Equal("Pass", data["CompletionType"]);
        Assert.Equal("0", data["NumBadPages"]);
    }

    [Fact]
    public void ClassicUnnamedFieldsAreReadByPosition()
    {
        var data = EventXml.ParseData("""
            <Event xmlns="http://schemas.microsoft.com/win/2004/08/events/event">
              <System><Provider Name="Application Error" /><EventID>1000</EventID></System>
              <EventData><Data>RainbowSix.exe</Data><Data>1.0.0.0</Data></EventData>
            </Event>
            """);

        Assert.Equal("RainbowSix.exe", Interpret("Application Error", "Application", 1000, data)!.Subject);
    }

    [Fact]
    public void XPathFiltersByEventIdAndUtcTime()
    {
        var xpath = WindowsEventCatalog.BuildXPath("Application", new DateTimeOffset(2026, 11, 17, 18, 0, 0, TimeSpan.FromHours(-6)));

        Assert.Equal("*[System[(EventID=1000 or EventID=1033 or EventID=1034) and TimeCreated[@SystemTime>='2026-11-18T00:00:00.000Z']]]", xpath);
    }

    [Theory]
    [InlineData("2026-11 Security Update (KB5132061) (26300.9974)", ChangeType.WindowsUpdate, "2026-11 Security Update (KB5132061) (26300.9974)", "KB5132061", false)]
    [InlineData("NVIDIA - Display - 32.0.15.6094", ChangeType.DriverUpdate, "NVIDIA - Display", "32.0.15.6094", false)]
    [InlineData("Security Intelligence Update for Microsoft Defender Antivirus - KB2267602 (Version 1.463.504.0) - Current Channel (Broad)",
        ChangeType.WindowsUpdate, "Microsoft Defender security intelligence", "1.463.504.0", true)]
    [InlineData("9NRZT3Q9R3DL-Microsoft.WindowsAppRuntime.2", ChangeType.WindowsUpdate, "Microsoft.WindowsAppRuntime.2", null, true)]
    public void UpdateTitlesAreClassified(string title, ChangeType type, string name, string? version, bool minor)
    {
        Assert.Equal(new SystemChange(type, name, version, minor), WindowsEventInterpreter.ParseUpdateTitle(title));
    }

    [Fact]
    public void ServiceInstallOfAKernelDriverIsADriverChange()
    {
        var result = Interpret("Service Control Manager", "System", 7045, new()
        {
            ["ServiceName"] = "IOMap",
            ["ImagePath"] = @"\??\C:\WINDOWS\system32\drivers\IOMap64.sys",
            ["ServiceType"] = "kernel mode driver",
            ["StartType"] = "demand start",
        });

        Assert.Equal(new SystemChange(ChangeType.DriverInstalled, "IOMap", null, false), result!.Change);
        Assert.Equal(@"\??\C:\WINDOWS\system32\drivers\IOMap64.sys", result.FilePath);
    }

    [Fact]
    public void MsiInstallerFieldsArePositional()
    {
        var installed = Interpret("MsiInstaller", "Application", 1033, new()
        {
            ["0"] = "Corsair Device Control Service", ["1"] = "1.9.18", ["2"] = "1033", ["3"] = "0", ["4"] = "Corsair",
        });
        var removed = Interpret("MsiInstaller", "Application", 1034, new() { ["0"] = "Corsair Device Control Service", ["1"] = "1.9.18", ["3"] = "0" });

        Assert.Equal(new SystemChange(ChangeType.ProgramInstalled, "Corsair Device Control Service", "1.9.18", false), installed!.Change);
        Assert.Equal("Corsair", installed.Detail);
        Assert.Equal(ChangeType.ProgramRemoved, removed!.Change!.Type);
    }

    private static DiagnosticEvent? Interpret(string provider, string channel, int id, Dictionary<string, string> data) =>
        WindowsEventInterpreter.Interpret(new RawWindowsEvent(provider, channel, id, Time, 1, 1, data, null));
}
