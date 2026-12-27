using SystemTrace.Windows.Metrics;

namespace SystemTrace.Windows.Tests;

public class CounterMathTests
{
    [Theory]
    [InlineData("chrome", "chrome")]
    [InlineData("chrome#12", "chrome")]
    [InlineData("Microsoft.CodeAnalysis.LanguageServer", "Microsoft.CodeAnalysis.LanguageServer")]
    public void ProcessInstancesGroupUnderTheirProgram(string instance, string program)
    {
        Assert.Equal(program, CounterMath.ProcessName(instance));
    }

    [Fact]
    public void ProcessesArePairedByIdentityWhenWindowsRenamesThem()
    {
        var before = new Dictionary<string, (long Id, long Started)>
        {
            ["app"] = (10, 100), ["app#1"] = (20, 200), ["app#2"] = (30, 300),
        };

        // Process 10 exited, so Windows moved the others up; ID 30 now belongs to a newly started process.
        var now = new Dictionary<string, (long Id, long Started)> { ["app"] = (20, 200), ["app#1"] = (30, 999) };

        Assert.Equal(new Dictionary<string, string> { ["app"] = "app#1" }, CounterMath.PairProcesses(before, now));
    }

    [Fact]
    public void CpuTotalIsNeverLessThanItsBusiestCoreAloneMakesIt()
    {
        var user = new Dictionary<string, double> { ["0"] = 40, ["1"] = 0, ["2"] = 0, ["3"] = 0, ["_Total"] = 0 };
        var privileged = new Dictionary<string, double> { ["0"] = 12, ["1"] = 0, ["2"] = 0, ["3"] = 4, ["_Total"] = 0 };

        // Windows' own "_Total" of 0 is what recordings showed on real PCs while a core was half busy.
        Assert.Equal((14, 52), CounterMath.CpuUtilization(user, privileged));
    }

    [Fact]
    public void CpuCoreIsCappedAndUnreadableCpuIsNotZero()
    {
        var user = new Dictionary<string, double> { ["0"] = 60.3 };

        Assert.Equal((100, 100), CounterMath.CpuUtilization(user, new Dictionary<string, double> { ["0"] = 40.2 }));
        Assert.Null(CounterMath.CpuUtilization(user, new Dictionary<string, double>()));
        Assert.Null(CounterMath.CpuUtilization(new Dictionary<string, double>(), new Dictionary<string, double>()));
    }

    [Fact]
    public void DiskThatCompletedNothingHasNoResponseTime()
    {
        Assert.Null(CounterMath.LatencyMs(0, transfersPerSecond: 0));
        Assert.Equal(2.5, CounterMath.LatencyMs(0.0025, transfersPerSecond: 40));
    }

    [Fact]
    public void ProcessGpuIsTheBusiestEngineTypeAfterAddingItsEnginesOfThatType()
    {
        var instances = new Dictionary<string, double>
        {
            ["pid_200_luid_0x0_0xD2E6_phys_0_eng_0_engtype_3D"] = 25,
            ["pid_200_luid_0x0_0xD2E6_phys_0_eng_1_engtype_3D"] = 10,
            ["pid_200_luid_0x0_0xD2E6_phys_0_eng_3_engtype_VideoDecode"] = 30,
            ["pid_300_luid_0x0_0xD2E6_phys_0_eng_1_engtype_Copy"] = 5,
        };

        var byProcess = CounterMath.GpuByProcess(instances);

        Assert.Equal(35, byProcess[200]); // 3D: 25 + 10, busier than VideoDecode's 30.
        Assert.Equal(5, byProcess[300]);
        Assert.Equal(200, CounterMath.ProcessId("pid_200_luid_0x0_0xD2E6_phys_0"));
        Assert.Null(CounterMath.ProcessId("_Total"));
    }

    [Fact]
    public void GpuUtilizationAddsUpProcessesPerEngineTypeAndReportsTheBusiestType()
    {
        var instances = new Dictionary<string, double>
        {
            ["pid_100_luid_0x0_0xD2E6_phys_0_eng_0_engtype_3D"] = 40,
            ["pid_200_luid_0x0_0xD2E6_phys_0_eng_0_engtype_3D"] = 25,
            ["pid_200_luid_0x0_0xD2E6_phys_0_eng_3_engtype_VideoDecode"] = 80,
            ["pid_300_luid_0x0_0xD2E6_phys_0_eng_1_engtype_Copy"] = 5,
        };

        var (overall, threeD) = CounterMath.GpuUtilization(instances);

        Assert.Equal(65, threeD);
        Assert.Equal(80, overall);
    }

    [Fact]
    public void GpuUtilizationIsCappedAt100()
    {
        var (overall, threeD) = CounterMath.GpuUtilization(new Dictionary<string, double>
        {
            ["pid_1_luid_0x0_0x1_phys_0_eng_0_engtype_3D"] = 70,
            ["pid_2_luid_0x0_0x1_phys_0_eng_0_engtype_3D"] = 45,
        });

        Assert.Equal(100, threeD);
        Assert.Equal(100, overall);
    }

    [Theory]
    [InlineData("0 C:", "0")]
    [InlineData("1 D: E:", "1")]
    [InlineData("_Total", null)]
    public void DiskNumberIsTheLeadingNumber(string instance, string? expected)
    {
        Assert.Equal(expected, CounterMath.DiskNumber(instance));
    }

    [Theory]
    [InlineData(95, 5)]
    [InlineData(100.4, 0)]
    [InlineData(-0.3, 100)]
    public void ActiveTimeIsTheInverseOfIdleTimeClamped(double idle, double active)
    {
        Assert.Equal(active, CounterMath.ActivePercent(idle), precision: 6);
    }
}
