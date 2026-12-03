using SystemTrace.Core.Analysis;
using SystemTrace.Core.Models;

namespace SystemTrace.Core.Tests;

public class InventoryDiffTests
{
    private static readonly DateTimeOffset Then = new(2026, 11, 3, 12, 0, 0, TimeSpan.FromHours(-6));

    [Fact]
    public void FindsAddedRemovedAndChangedButIgnoresRunningState()
    {
        var older = Scan(
            Driver("IOMap", "3.1.0.0", "Disabled", "Running"),
            Driver("nvlddmkm", "32.0.15.6094", "Manual", "Running"),
            Program("Armoury Crate", "6.5.14.0"));
        var newer = Scan(
            Driver("iomap", "3.2.0.0", "Disabled", "Stopped"), // Key matched ignoring case; state change ignored.
            Driver("nvlddmkm", "32.0.15.6094", "Manual", "Stopped"),
            Program("Corsair iCUE", "5.20"));

        var differences = InventoryDiff.Compare(older, newer);

        Assert.Equal(
            [(InventoryChangeKind.Removed, "Armoury Crate"), (InventoryChangeKind.Changed, "iomap"), (InventoryChangeKind.Added, "Corsair iCUE")],
            differences.Select(d => (d.Kind, d.Item.Name)));
        Assert.Equal("version 3.1.0.0 → 3.2.0.0", InventoryDiff.Describe(differences[1]));
    }

    [Fact]
    public void ACategoryThatCouldntBeReadIsLeftOutInsteadOfLookingRemoved()
    {
        var older = Scan(Driver("IOMap", "3.2.0.0", "Disabled", "Running"), Program("Armoury Crate", "6.5.14.0"));
        var newer = Scan(Program("Armoury Crate", "6.5.14.0")) with { Unreadable = [InventoryCategory.Driver] };

        Assert.Empty(InventoryDiff.Compare(older, newer, newer.Unreadable.ToHashSet()));
    }

    [Fact]
    public void AChangedStartModeIsAChange()
    {
        var older = Scan(new InventoryItem(InventoryCategory.Service, "ArmouryCrateService", "Armoury Crate Service", null, "ASUSTeK", null, "x.exe", "Auto", "Running"));
        var newer = Scan(new InventoryItem(InventoryCategory.Service, "ArmouryCrateService", "Armoury Crate Service", null, "ASUSTeK", null, "x.exe", "Disabled", "Stopped"));

        var difference = Assert.Single(InventoryDiff.Compare(older, newer));

        Assert.Equal("Auto → Disabled", InventoryDiff.Describe(difference));
    }

    [Fact]
    public void PerUserServiceSuffixesAndRandomDriverFileNamesArentChanges()
    {
        // After a reboot: per-user services get a new random suffix, and CPU-Z's driver a new random file name.
        var older = Scan(
            new InventoryItem(InventoryCategory.Service, "CaptureService_3fa7bd5", "CaptureService_3fa7bd5", null, "Microsoft", null, "svchost.exe -k LocalService", "Manual", "Stopped"),
            new InventoryItem(InventoryCategory.Driver, "cpuz160", "cpuz160", null, null, null, @"C:\ProgramData\CPUID Software\sdk\DQqZmQb715", "Manual", "Running"));
        var newer = Scan(
            new InventoryItem(InventoryCategory.Service, "CaptureService_8c21e04", "CaptureService_8c21e04", null, "Microsoft", null, "svchost.exe -k LocalService", "Manual", "Stopped"),
            new InventoryItem(InventoryCategory.Driver, "cpuz160", "cpuz160", null, null, null, @"C:\ProgramData\CPUID Software\sdk\Rhjql4i6", "Manual", "Running"));

        Assert.Empty(InventoryDiff.Compare(older, newer));
    }

    private static InventorySnapshot Scan(params InventoryItem[] items) => new(Then, "Windows 11", items, []);

    private static InventoryItem Driver(string name, string version, string start, string state) =>
        new(InventoryCategory.Driver, name, name, version, "ASUSTeK Computer Inc.", null, $@"C:\Windows\System32\drivers\{name}.sys", start, state);

    private static InventoryItem Program(string name, string version) =>
        new(InventoryCategory.Program, name, name, version, null, null, null, null, null);
}
