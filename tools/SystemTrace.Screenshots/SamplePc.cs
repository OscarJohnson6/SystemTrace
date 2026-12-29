using SystemTrace.Core.Interfaces;
using SystemTrace.Core.Models;
using SystemTrace.Services;
using SystemTrace.Storage;

namespace SystemTrace.Screenshots;

/// <summary>
/// A PC that doesn't exist, with a believable problem: the graphics driver was updated, and crashes followed.
/// Makers and programs are invented, so nothing here describes a real computer or blames a real product.
/// </summary>
internal sealed partial class SamplePc : IEventLogProvider, IConfigurationProvider
{
    private const string GraphicsMaker = "Fabrikam";
    private static readonly string[] Logs = ["System", "Application"];
    private const ulong GiB = 1024UL * 1024 * 1024;

    private readonly DateTimeOffset _today = new(DateTime.Today.AddHours(12));
    private readonly Random _random = new(7); // Fixed, so the pictures only change when the app does.
    private long _record = 1000;

    public string CatalogVersion => "sample";

    private DateTimeOffset At(int daysAgo, double hour) => _today.AddDays(-daysAgo).AddHours(hour - 12);

    // ---- What Windows' logs would hold ----

    public Task<EventCollectionResult> CollectAsync(DateTimeOffset? since, CancellationToken cancellationToken = default)
    {
        var events = Events().Where(e => since is null || e.Timestamp >= since).ToList();
        IReadOnlyList<EventSourceResult> sources = Logs
            .Select(log => new EventSourceResult(log, EventSourceStatus.Read, events.Count(e => e.Channel == log), null) { OldestRecord = At(120, 9) })
            .ToList();
        return Task.FromResult(new EventCollectionResult(since, events, sources));
    }

    private IEnumerable<DiagnosticEvent> Events()
    {
        _record = 1000;
        var stopCode = new BugCheck(0x116, 0xFFFFA10212345010, 0xFFFFF80012340000, 0xFFFFFFFFC000009A, 0x4);
        foreach (var at in new[] { At(16, 20.4), At(9, 21.7), At(2, 19.25) })
        {
            yield return Event("Microsoft-Windows-Kernel-Power", "System", 41, at, EventSeverity.Critical, EventKind.UnexpectedShutdown,
                "The system has rebooted without cleanly shutting down first.") with { BugCheck = stopCode };
            yield return Event("Microsoft-Windows-WER-SystemErrorReporting", "System", 1001, at.AddSeconds(40), EventSeverity.Error, EventKind.BugCheckReport,
                "The computer has rebooted from a bugcheck.") with { BugCheck = stopCode };
        }

        foreach (var at in new[] { At(17, 18.2), At(13, 21), At(9, 20.9), At(6, 22.1), At(2, 18.8) })
        {
            yield return Event("Display", "System", 4101, at, EventSeverity.Warning, EventKind.DisplayDriverRecovery,
                "Display driver fbkgpu stopped responding and has successfully recovered.") with { Subject = "fbkgpu" };
        }

        foreach (var at in new[] { At(25, 15), At(21, 11.5), At(14, 16.2), At(14, 17), At(8, 10.4), At(5, 14.1), At(1, 16.6) })
        {
            yield return Event("Application Error", "Application", 1000, at, EventSeverity.Error, EventKind.ApplicationCrash,
                "Faulting application name: PhotoDesk.exe, version: 4.2.0.0, exception code: 0xc0000005") with { Subject = "PhotoDesk.exe" };
        }

        foreach (var at in new[] { At(23, 8.1), At(11, 8.2), At(4, 8.1) })
        {
            yield return Event("Service Control Manager", "System", 7031, at, EventSeverity.Error, EventKind.ServiceFailure,
                "The Northwind Sync service terminated unexpectedly.") with { Subject = "Northwind Sync" };
        }

        yield return Event("Microsoft-Windows-MemoryDiagnostics-Results", "System", 1101, At(8, 9.5), EventSeverity.Information, EventKind.HardwareTest,
            "The Windows Memory Diagnostic tested the computer's memory and detected no errors.") with
        { Test = new HardwareTestResult("Windows Memory Diagnostic", TestOutcome.Passed, 0, "No errors found") };

        yield return Change(ChangeType.DriverUpdate, $"{GraphicsMaker} - Display - 31.0.12.4010", "31.0.12.4010", At(80, 10));
        yield return Change(ChangeType.DriverUpdate, $"{GraphicsMaker} - Display - 31.0.14.2200", "31.0.14.2200", At(18, 9.3));
        yield return Change(ChangeType.WindowsUpdate, "Cumulative Update for Windows 11 (KB5000001)", "KB5000001", At(47, 7));
        yield return Change(ChangeType.WindowsUpdate, "Cumulative Update for Windows 11 (KB5000002)", "KB5000002", At(20, 7.2));
        yield return Change(ChangeType.DriverUpdate, "Contoso - Net - 10.3.0.18", "10.3.0.18", At(27, 7.4));
        yield return Change(ChangeType.ProgramInstalled, "PhotoDesk", "4.1.0", At(60, 13));
        yield return Change(ChangeType.ProgramInstalled, "PhotoDesk", "4.2.0", At(26, 13.5));
        yield return Change(ChangeType.ProgramInstalled, "Northwind Sync", "2.8.1", At(24, 19));
        yield return Change(ChangeType.ProgramInstalled, "Skyward Racer", "1.6.0", At(12, 18));
    }

    private DiagnosticEvent Change(ChangeType type, string name, string version, DateTimeOffset at) =>
        Event("Sample", type is ChangeType.ProgramInstalled ? "Application" : "System", 1, at, EventSeverity.Information, EventKind.SystemChange, $"Installed: {name}")
        with { Change = new SystemChange(type, name, version, Minor: false) };

    private DiagnosticEvent Event(string provider, string channel, int id, DateTimeOffset at, EventSeverity severity, EventKind kind, string message) =>
        new(provider, channel, id, at, severity, kind) { RecordId = _record++, Message = message };

    // ---- The hardware ----

    public Task<ConfigurationSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default)
    {
        MemoryModule Module(string slot) => new(slot, "DDR5", 16 * GiB, 5600, 5600, 1100, "Contoso", "CT-16-5600");
        return Task.FromResult(new ConfigurationSnapshot(
            new SystemInfo(
                "SAMPLE-PC", "Contoso Desktop 5",
                new OperatingSystemInfo("Windows", "Windows 11 Home", "25H2", "10.0.26200", "X64"),
                new CpuInfo("Contoso C7 8-Core Processor", 16), new MemoryInfo(32 * GiB), DateTimeOffset.Now),
            new FirmwareInfo("Contoso", "2.10", new DateOnly(2026, 5, 12)),
            [Module("DIMM_A2"), Module("DIMM_B2")],
            [new GpuInfo($"{GraphicsMaker} Vista 700", "31.0.14.2200", null, new DateOnly(2026, 11, 20)) { DedicatedMemoryBytes = 12 * GiB }])
        {
            Disks = [new DiskInfo(0, "Contoso NVMe 1TB", 1000 * 1000 * 1000 * 1000UL, ["C:"])],
        });
    }

    // ---- What SystemTrace itself saved ----

    public void FillHistory(HistoryStore store)
    {
        store.AddNote(At(18, 9.5), "Updated the graphics driver");
        store.AddNote(At(8, 9.6), "Ran the Windows memory test: no errors");

        SaveScan(store, At(28, 10), after: false);
        SaveScan(store, At(3, 10), after: true);

        SaveRecording(store, At(5, 20), minutes: 6, game: false, crashed: false);
        SaveRecording(store, At(2, 18.9), minutes: 21, game: true, crashed: true); // Ends as the last crash happens.
        SaveRecording(store, At(1, 19), minutes: 12, game: true, crashed: false);
    }

    private void SaveRecording(HistoryStore store, DateTimeOffset start, int minutes, bool game, bool crashed)
    {
        var id = store.StartRecordingSession(start, TimeSpan.FromSeconds(1));
        var samples = new List<MetricSample>();
        var programs = new List<ProcessSample>();
        double cpu = 8, gpu = 3, vram = 1.4;
        for (var second = 0; second < minutes * 60; second++)
        {
            // Loading, playing, a menu now and then: values drift toward a target instead of jumping, as real ones do.
            var playing = game && second > 70 && second % 420 > 45;
            cpu = Drift(cpu, playing ? 46 : 9, 5);
            gpu = Drift(gpu, playing ? 88 : 6, 6);
            vram += ((game && second > 40 ? 8.6 : 1.4) - vram) * 0.03;
            var at = start.AddSeconds(second);
            samples.Add(new MetricSample(at, new Dictionary<string, double>
            {
                [MetricNames.CpuTotal] = cpu,
                [MetricNames.CpuBusiestCore] = Math.Min(100, (cpu * 1.45) + (_random.NextDouble() * 10)),
                [MetricNames.MemoryUsed] = 38 + (vram * 2.2) + _random.NextDouble(),
                [MetricNames.GpuUtilization] = gpu,
                [MetricNames.GpuDedicatedMemory] = vram * GiB,
                [MetricNames.DiskActive("0")] = Math.Max(0, (second is > 40 and < 75 && game ? 70 : 3) + (_random.NextDouble() * 6) - 3),
                [MetricNames.DiskLatency("0")] = 0.2 + (_random.NextDouble() * 0.4),
            }));

            if (second % 5 == 0)
            {
                List<ProcessUsage> busiest =
                [
                    new("PhotoDesk", 1, 1.5 + _random.NextDouble(), (long)(0.6 * GiB), 20_000) { GpuPercent = 1, GpuDedicatedBytes = (long)(0.3 * GiB) },
                    new("chatter", 4, 1 + _random.NextDouble(), (long)(0.5 * GiB), 90_000) { GpuPercent = 0.5, GpuDedicatedBytes = (long)(0.2 * GiB) },
                    new("Northwind Sync", 1, 0.4, (long)(0.1 * GiB), 400_000) { GpuPercent = 0, GpuDedicatedBytes = 0 },
                ];
                if (game)
                {
                    busiest.Insert(0, new("SkywardRacer", 1, Math.Max(1, cpu - 7), (long)(5.8 * GiB), 2_500_000) { GpuPercent = Math.Max(0, gpu - 3), GpuDedicatedBytes = (long)(vram * 0.85 * GiB) });
                }

                programs.Add(new ProcessSample(at, busiest));
            }
        }

        store.SaveSamples(id, samples);
        store.SaveProcessSamples(id, programs);
        if (!crashed)
        {
            store.FinishRecordingSession(id, start.AddMinutes(minutes));
        }
    }

    private double Drift(double value, double target, double noise) =>
        Math.Clamp(value + ((target - value) * 0.15) + ((_random.NextDouble() - 0.5) * noise), 0, 100);

    private static void SaveScan(HistoryStore store, DateTimeOffset at, bool after)
    {
        InventoryItem Driver(string key, string name, string version, string publisher, DateOnly date, long size, string state = "Running") =>
            new(InventoryCategory.Driver, key, name, version, publisher, date, $@"C:\Windows\System32\drivers\{key}.sys", "Manual", state) { SizeBytes = size };
        InventoryItem Program(string name, string version, string publisher, DateOnly date, long size) =>
            new(InventoryCategory.Program, name, name, version, publisher, date, $@"C:\Program Files\{name}", null, null) { SizeBytes = size };
        InventoryItem Service(string name, string publisher, string state) =>
            new(InventoryCategory.Service, name, name, "1.0", publisher, null, $@"C:\Program Files\{name}\service.exe", "Automatic", state);
        InventoryItem Startup(string name) => new(InventoryCategory.Startup, name, name, null, null, null, $@"C:\Program Files\{name}", null, null);

        var day = DateOnly.FromDateTime(at.LocalDateTime);
        List<InventoryItem> items =
        [
            Driver("fbkgpu", "Fabrikam graphics driver", after ? "31.0.14.2200" : "31.0.12.4010", "Fabrikam", day.AddDays(after ? -15 : -60), 68_400_000),
            Driver("ctsnet", "Contoso network adapter", "10.3.0.18", "Contoso", day.AddDays(-24), 1_250_000),
            Driver("ctsaudio", "Contoso audio", "6.0.9.1", "Contoso", new DateOnly(2026, 3, 4), 5_900_000),
            Driver("ctsnvme", "Contoso NVMe controller", "4.1.0.2", "Contoso", new DateOnly(2026, 1, 22), 310_000),
            Driver("nwfilter", "Northwind file filter", "2.8.0.0", "Northwind Traders", new DateOnly(2026, 9, 9), 142_000),
            Driver("tailspin", "Tailspin controller support", "1.4.2.0", "Tailspin Toys", new DateOnly(2025, 11, 30), 88_000),
            Driver("storport", "Storage port driver", "10.0.26200.1", "Microsoft Corporation", new DateOnly(2026, 4, 1), 730_000),
            Program("PhotoDesk", "4.2.0", "Adventure Works", day.AddDays(-23), 812_000_000),
            Program("Chatter", "9.1.3", "Wingtip", new DateOnly(2026, 8, 2), 390_000_000),
            Service("Contoso Audio Service", "Contoso", "Running"),
            Service("PhotoDesk Updater", "Adventure Works", "Stopped"),
            Startup("Chatter"),
        ];
        if (after)
        {
            items.Add(Program("Skyward Racer", "1.6.0", "Tailspin Toys", day.AddDays(-9), 48_700_000_000));
            items.Add(Program("Northwind Sync", "2.8.1", "Northwind Traders", day.AddDays(-21), 164_000_000));
            items.Add(Service("Northwind Sync", "Northwind Traders", "Running"));
            items.Add(Startup("Northwind Sync"));
        }

        store.SaveInventory(new InventorySnapshot(at, "Windows 11 Home 25H2", items, []));
    }
}
