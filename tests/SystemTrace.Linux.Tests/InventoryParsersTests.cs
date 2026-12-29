using SystemTrace.Core.Models;
using SystemTrace.Linux.Inventory;

namespace SystemTrace.Linux.Tests;

public class InventoryParsersTests
{
    [Fact]
    public void InstalledPackagesAreListedAndRemovedOnesArent()
    {
        const string status = """
            Package: demo
            Status: install ok installed
            Maintainer: Demo Team <demo@example.com>
            Installed-Size: 10
            Architecture: arm64
            Version: 1.2-3
            Description: short text
             Version: 9 in a longer text isn't the version

            Package: gone
            Status: deinstall ok config-files
            Architecture: arm64
            Version: 1.0

            """;

        var item = Assert.Single(InventoryParsers.Packages(status.ReplaceLineEndings("\n"), p => p == "demo:arm64" ? new DateOnly(2026, 11, 8) : null));

        Assert.Equal(("demo:arm64", "demo", "1.2-3", "Demo Team"), (item.Key, item.Name, item.Version, item.Publisher));
        Assert.Equal(new DateOnly(2026, 11, 8), item.Date);
        Assert.Equal(10 * 1024, item.SizeBytes);
    }

    [Fact]
    public void ServicesCombineWhatExistsWithWhatRuns()
    {
        const string files = "web.service enabled enabled\nspare.service disabled enabled\nuser@.service static -\n";
        const string shown = "Id=web.service\nDescription=Web server\nFragmentPath=/etc/systemd/system/web.service\nUnitFileState=enabled\nSubState=running\n\n"
            + "Id=user@1000.service\nDescription=User Manager\nFragmentPath=/usr/lib/systemd/system/user@.service\nUnitFileState=static\nSubState=running\n\n"
            + "Id=missing.service\nDescription=missing.service\nFragmentPath=\nUnitFileState=\nSubState=dead\n";

        var services = InventoryParsers.Services(files, shown).OrderBy(s => s.Key, StringComparer.Ordinal).ToList();

        // Not "missing" (only mentioned by something) and not the template "user@".
        Assert.Equal(["spare.service", "user@1000.service", "web.service"], services.Select(s => s.Key));
        Assert.Equal(["Stopped", "Running", "Running"], services.Select(s => s.State));
        Assert.Equal(["disabled", "static", "enabled"], services.Select(s => s.Setting));
        Assert.Equal("Web server (web.service)", services[2].Name);
    }

    [Fact]
    public void AKernelUpdateDoesntLookLikeEveryDriverMoved()
    {
        static InventoryItem Driver(string kernel) => InventoryParsers.Drivers(
            ["snd_demo"], $"filename:       /lib/modules/{kernel}/kernel/sound/snd-demo.ko.xz\ndescription:    Demo sound\nalias:          a:b\n").Single();

        Assert.Equal("Demo sound (snd_demo)", Driver("6.12.1").Name);
        Assert.Equal("kernel/sound/snd-demo.ko.xz", Driver("6.12.1").Path);
        Assert.Equal(Driver("6.12.1"), Driver("6.18.60+rpt"));
    }

    [Fact]
    public void ADriverWithoutDetailsKeepsItsName() =>
        Assert.Equal("demo", InventoryParsers.Drivers(["demo"], string.Empty).Single().Name);

    [Fact]
    public void SwitchedOffStartupEntriesAreLeftOut()
    {
        Assert.Equal("Demo", InventoryParsers.Startup("demo.desktop", "[Desktop Entry]\nName=Demo\nExec=demo --quiet\n[Other]\nName=x\n")?.Name);
        Assert.Null(InventoryParsers.Startup("demo.desktop", "[Desktop Entry]\nName=Demo\nExec=demo\nHidden=true\n"));
    }
}
