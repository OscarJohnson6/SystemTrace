using SystemTrace.Core.Models;

namespace SystemTrace.Linux.Tests;

/// <summary>Made-up /sys folders, shaped like those of an Intel PC, an AMD PC and a Raspberry Pi.</summary>
public sealed class HardwareTests : IDisposable
{
    private readonly string _sys = Directory.CreateTempSubdirectory("systemtrace-sys-").FullName;

    public void Dispose() => Directory.Delete(_sys, recursive: true);

    [Fact]
    public void IntelsWholeChipIsUsedRatherThanOneCore()
    {
        Sensor(0, "nvme", ("temp1_input", "61000"));
        Sensor(1, "coretemp", ("temp1_label", "Package id 0"), ("temp1_input", "55000"), ("temp2_label", "Core 0"), ("temp2_input", "70000"));

        Assert.Equal(55, Read()[MetricNames.CpuTemperature]);
    }

    [Fact]
    public void AmdsRealTemperatureWinsOverTheOneForTheFan()
    {
        Sensor(0, "k10temp", ("temp1_label", "Tctl"), ("temp1_input", "75000"), ("temp2_label", "Tdie"), ("temp2_input", "48000"));

        Assert.Equal(48, Read()[MetricNames.CpuTemperature]);
    }

    [Fact]
    public void WithoutAKnownSensorTheThermalZoneOfTheCpuIsUsed()
    {
        File("class/thermal/thermal_zone0/type", "acpitz");
        File("class/thermal/thermal_zone0/temp", "20000");
        File("class/thermal/thermal_zone1/type", "x86_pkg_temp");
        File("class/thermal/thermal_zone1/temp", "44000");

        Assert.Equal(44, Read()[MetricNames.CpuTemperature]);
    }

    [Theory]
    [InlineData("-273000")]
    [InlineData("255000")]
    [InlineData("banana")]
    public void NonsenseIsLeftOut(string reading)
    {
        Sensor(0, "cpu_thermal", ("temp1_input", reading));

        Assert.Empty(Read());
    }

    [Fact]
    public void AnAmdCardGivesItsLoadMemoryAndTemperature()
    {
        Card("card1", "amdgpu", ("gpu_busy_percent", "37"), ("mem_info_vram_used", "1073741824"));
        Sensor(0, "amdgpu", ("temp1_input", "66000"));

        var values = Read();

        Assert.Equal((37, 1073741824, 66), (values[MetricNames.GpuUtilization], values[MetricNames.GpuDedicatedMemory], values[MetricNames.GpuTemperature]));
    }

    [Fact]
    public void ARaspberryPisLoadIsItsBusiestQueueSinceTheLastReading()
    {
        const string Header = "queue\ttimestamp\tjobs\truntime\n";
        Card("card0", "v3d", ("gpu_stats", Header + "bin\t1000\t0\t100\nrender\t1000\t0\t200\ncpu\t1000\t0\t0\n"));
        var sensors = new LinuxSensors(_sys);
        var first = new Dictionary<string, double>();
        var second = new Dictionary<string, double>();

        sensors.Read(first);
        Card("card0", "v3d", ("gpu_stats", Header + "bin\t2000\t0\t150\nrender\t2000\t0\t500\ncpu\t2000\t0\t900\n"));
        sensors.Read(second);

        Assert.Empty(first); // Totals since the start say nothing about now.
        Assert.Equal(30, second[MetricNames.GpuUtilization]);
    }

    [Fact]
    public void DrivesGetTheirNameSizeAndWhereTheyAreInUse()
    {
        Drive("sda", "4096", model: "Example SSD 1TB  ");
        File("block/sda/sda1/dev", "8:1\n");
        File("block/sda/sda2/dev", "8:2\n");
        Drive("sdb", "2048", model: "        "); // Some USB adapters give only spaces.
        Drive("sdc", "0", model: "Card reader");
        Drive("sr0", "2048", model: "DVD");
        File("block/loop0/size", "8");
        const string Mounts = """
            25 1 8:2 / / rw,noatime shared:1 - ext4 /dev/sda2 rw
            26 1 8:1 / /boot/my\040files rw - vfat /dev/sda1 rw
            27 1 8:2 /etc/hosts /etc/hosts rw - ext4 /dev/sda2 rw
            28 1 8:16 / /media/someone/STICK rw - vfat /dev/sdb rw
            """;

        var disks = LinuxHardware.ReadDisks(_sys, Mounts.ReplaceLineEndings("\n"));

        Assert.Equal(["sda", "sdb"], disks.Select(d => d.Name));
        Assert.Equal(("Example SSD 1TB", 4096UL * 512), (disks[0].Model, disks[0].SizeBytes));
        Assert.Equal(["/", "/boot/my files"], disks[0].DriveLetters);
        Assert.Null(disks[1].Model);
        Assert.Empty(disks[1].DriveLetters); // A stick's place holds the user's name.
        Assert.True(disks[0].Is("sda"));
        Assert.False(disks[0].Is("0"));
    }

    [Fact]
    public void GraphicsCardsAreNamedFromTheSystemsOwnList()
    {
        Card("card0", "amdgpu", ("vendor", "0x1002\n"), ("device", "0x73ff\n"), ("mem_info_vram_total", "8573157376\n"));
        Card("card1", "vc4-drm");
        Directory.Delete(Path.Combine(_sys, "class/drm/card1/device/drm/renderD128")); // Only drives a screen.
        const string List = "1001  Other\n\t73ff  Wrong\n1002  Advanced Micro Devices, Inc.\n\t73ff  Navi 23 [Example RX 6600]\n";

        var card = Assert.Single(LinuxHardware.ReadGpus(_sys, "6.12", () => List));

        Assert.Equal(("AMD Example RX 6600", "amdgpu in Linux 6.12", 8573157376UL), (card.Name, card.DriverVersion, card.DedicatedMemoryBytes));
        Assert.Equal("NVIDIA graphics", LinuxHardware.PciName("10de", "1234", null));
    }

    private Dictionary<string, double> Read()
    {
        var values = new Dictionary<string, double>();
        new LinuxSensors(_sys).Read(values);
        return values;
    }

    private void Sensor(int number, string name, params (string File, string Text)[] files)
    {
        File($"class/hwmon/hwmon{number}/name", name + "\n");
        foreach (var (file, text) in files)
        {
            File($"class/hwmon/hwmon{number}/{file}", text + "\n");
        }
    }

    private void Card(string card, string driver, params (string File, string Text)[] files)
    {
        Directory.CreateDirectory(Path.Combine(_sys, $"class/drm/{card}/device/drm/renderD128"));
        File($"class/drm/{card}/device/uevent", $"DRIVER={driver}\nMODALIAS=x\n");
        foreach (var (file, text) in files)
        {
            File($"class/drm/{card}/device/{file}", text);
        }
    }

    private void Drive(string name, string sectors, string model)
    {
        File($"block/{name}/size", sectors + "\n");
        File($"block/{name}/dev", name == "sdb" ? "8:16\n" : "99:0\n");
        File($"block/{name}/device/model", model + "\n");
    }

    private void File(string path, string text)
    {
        var full = Path.Combine(_sys, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        System.IO.File.WriteAllText(full, text);
    }
}
