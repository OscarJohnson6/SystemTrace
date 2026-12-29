using System.Globalization;
using System.Text;
using SystemTrace.Core.Analysis;
using SystemTrace.Core.Models;
using SystemTrace.Core.Reporting;
using SystemTrace.Storage;

namespace SystemTrace.Services;

/// <summary>What to export: a whole recording session, or the minutes recorded before a crash.</summary>
/// <param name="To">Inclusive. <see cref="DateTimeOffset.MaxValue"/> for a session that never stopped.</param>
/// <param name="CrashDetectedAt">Set for a crash view: when Windows recorded the crash after restarting.</param>
public sealed record RecordingExportRequest(
    string Title,
    DateTimeOffset From,
    DateTimeOffset To,
    TimeSpan Interval,
    RecordingSession? Session,
    DateTimeOffset? CrashDetectedAt,
    string? CrashDescription)
{
    public static RecordingExportRequest ForSession(RecordingSession session) =>
        new($"Recording #{session.Id}", session.StartedAt, session.StoppedAt ?? DateTimeOffset.MaxValue, session.Interval, session, null, null);

    public static RecordingExportRequest ForCrash(DateTimeOffset detectedAt, string description, CrashRecording context, TimeSpan interval) =>
        new($"Load before the {description.ToLowerInvariant()} recorded at {detectedAt.LocalDateTime:yyyy-MM-dd HH:mm}",
            context.Samples[0].Timestamp, context.LastSampleAt, interval, null, detectedAt, description);
}

public sealed record RecordingExportResult(string Path, long Bytes, int SampleCount, int EventCount);

/// <summary>
/// Writes one recording (or the minutes before a crash) as a self-contained JSON file: every sample at full
/// resolution, per-metric statistics, the hardware it ran on, and anything Windows logged meanwhile. Meant for
/// comparing how hard different programs push each component, or for giving to an AI assistant.
/// </summary>
public static class RecordingExporter
{
    public const int SchemaVersion = 1;

    public static string DefaultFileName(RecordingExportRequest request)
    {
        var what = request.Session is { } session
            ? string.Create(CultureInfo.InvariantCulture, $"recording-{session.Id}")
            : "recording-before-crash";
        return string.Create(CultureInfo.InvariantCulture, $"systemtrace-{what}-{request.From.LocalDateTime:yyyyMMdd-HHmmss}.json");
    }

    /// <summary>
    /// The configuration snapshot that describes the hardware during a recording: the last one taken before it
    /// started, or the first one after if none was.
    /// </summary>
    /// <remarks>
    /// Snapshots saved before SystemTrace recorded disks have none; their disk list is taken from the nearest later
    /// snapshot that has one, since disks rarely change and a label without the drive letter is much less useful.
    /// </remarks>
    public static ConfigurationSnapshot? HardwareAt(HistoryStore store, DateTimeOffset time)
    {
        var snapshots = store.GetSnapshots();
        var entry = snapshots.LastOrDefault(s => s.TakenAt <= time) ?? snapshots.FirstOrDefault();
        if (entry is null || store.LoadSnapshot(entry.Id) is not { } snapshot)
        {
            return null;
        }

        if (snapshot.Disks.Count == 0)
        {
            var withDisks = snapshots
                .Where(s => s.TakenAt > entry.TakenAt)
                .Select(s => store.LoadSnapshot(s.Id))
                .FirstOrDefault(s => s is { Disks.Count: > 0 });
            if (withDisks is not null)
            {
                snapshot = snapshot with { Disks = withDisks.Disks };
            }
        }

        return snapshot;
    }

    /// <param name="redact">Hide personal details; see <see cref="ReportRedactor"/>.</param>
    public static async Task<RecordingExportResult> ExportAsync(
        HistoryStore store, RecordingExportRequest request, string path, bool redact, CancellationToken cancellationToken = default)
    {
        var samples = store.GetSamples(request.From, request.To);
        var hardware = HardwareAt(store, request.From);
        var lastSample = samples.Count == 0 ? request.From : samples[^1].Timestamp;

        // A recording cut off by a crash is followed by Windows logging that crash at the next boot, so look a
        // little past the end of one that didn't stop cleanly.
        var endedUncleanly = request.Session is { StoppedAt: null } || request.CrashDetectedAt is not null;
        var eventsUntil = request.CrashDetectedAt ?? (endedUncleanly ? lastSample + CrashContext.MaxGap : lastSample);
        var events = store.GetEvents(request.From).Where(e => e.Timestamp <= eventsUntil).ToList();
        var notes = store.GetNotes().Where(n => n.At >= request.From && n.At <= lastSample).ToList();

        var export = Build(request, samples, hardware, events, notes, DateTimeOffset.Now, ReportExporter.ToolVersion()) with
        {
            Redacted = redact,
            Programs = ProcessAnalysis.Summarize(store.GetProcessSamples(request.From, request.To)),
        };
        var file = await ExportFile.WriteAsync(export, path, store, redact, cancellationToken);
        return new RecordingExportResult(file.Path, file.Bytes, samples.Count, events.Count);
    }

    /// <summary>The export document itself; separate from writing it so it can be tested with made-up samples.</summary>
    public static RecordingExport Build(
        RecordingExportRequest request,
        IReadOnlyList<MetricSample> samples,
        ConfigurationSnapshot? hardware,
        IReadOnlyList<DiagnosticEvent> events,
        IReadOnlyList<UserNote> notes,
        DateTimeOffset generatedAt,
        string toolVersion)
    {
        var summaries = RecordingAnalysis.Summarize(samples, request.Interval).Where(m => MetricContext.Applies(m, hardware));
        var metrics = summaries.Select(m =>
        {
            var context = MetricContext.Describe(m, hardware);
            return new ExportedMetric(
                m.Metric,
                context.Label,
                m.Display.Unit,
                Round(m.Min),
                Round(m.Average),
                Round(m.Max),
                m.MaxAt,
                context.Total is { } total ? Round(total) : null,
                m.Display.IsPercent ? m.TimeAtOrAboveHigh.TotalSeconds : null);
        }).ToList();

        // Columns rather than one object per sample: a day of one-second samples stays a manageable size.
        var columns = metrics.Select(m => m.Name).ToList();
        var divisors = columns.Select(c => MetricNames.Describe(c).Divisor).ToArray();
        var rows = samples.Select(s => new ExportedSample(
            s.Timestamp,
            columns.Select((c, i) => s.Values.TryGetValue(c, out var v) ? Round(v / divisors[i]) : (double?)null).ToList())).ToList();

        var session = request.Session is { } r
            ? new ExportedSession(r.Id, r.StartedAt, r.StoppedAt, r.StoppedAt is not null, r.Interval.TotalSeconds)
            : null;
        var crash = request.CrashDetectedAt is { } detected && samples.Count > 0
            ? new ExportedCrash(detected, request.CrashDescription, samples[^1].Timestamp, (detected - samples[^1].Timestamp).TotalSeconds)
            : null;

        return new RecordingExport(
            SchemaVersion,
            "systemtrace-recording",
            generatedAt,
            toolVersion,
            request.Title,
            samples.Count == 0 ? null : samples[0].Timestamp,
            samples.Count == 0 ? null : samples[^1].Timestamp,
            request.Interval.TotalSeconds,
            session,
            crash,
            hardware is null ? null : DescribeHardware(hardware),
            Definitions,
            metrics,
            events,
            notes,
            columns,
            rows);
    }

    internal static ExportedHardware DescribeHardware(ConfigurationSnapshot snapshot) => new(
        snapshot.System.HardwareModel,
        snapshot.System.OperatingSystem.Name,
        snapshot.System.Cpu.Model,
        snapshot.System.Cpu.LogicalProcessorCount,
        snapshot.System.Memory.TotalPhysicalBytes is { } ram ? Round(ram / GiB) : null,
        snapshot.MemoryModules.Select(m => new ExportedMemoryModule(
            m.Slot, m.MemoryType, m.CapacityBytes is { } c ? Round(c / GiB) : null, m.ConfiguredSpeedMts, m.PartNumber)).ToList(),
        snapshot.Gpus.Select(g => new ExportedGpu(
            g.Name, g.DedicatedMemoryBytes is { } v ? Round(v / GiB) : null, g.VendorDriverVersion ?? g.DriverVersion)).ToList(),
        snapshot.Disks.Select(d => new ExportedDisk(
            d.Number, d.Model, d.SizeBytes is { } s ? Round(s / GiB) : null, d.DriveLetters) { Name = d.Name }).ToList());

    private const double GiB = 1024.0 * 1024 * 1024;

    // Three decimals is far below what any counter measures (0.001% or about 1 MB), and keeps files readable.
    private static double Round(double value) => Math.Round(value, 3);

    private static readonly IReadOnlyDictionary<string, string> Definitions = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["samples"] = "One row per sample. values[i] is the metric named in columns[i], in that metric's unit; null means the metric couldn't be read at that moment, not zero.",
        ["cpu.total.utilization_percent"] = "Average use across all logical processors, as Task Manager's CPU figure.",
        ["cpu.core.max.utilization_percent"] = "The busiest single logical processor at that moment. One saturated core can limit a program while the total looks low.",
        ["memory.used_percent"] = "Physical memory in use.",
        ["gpu.utilization_percent"] = "The busiest GPU engine type, which is what Task Manager shows as GPU utilization.",
        ["gpu.vram.dedicated_bytes"] = "Dedicated video memory allocated (shown in GiB). Allocated is not busy: a GPU can hold full VRAM while idle. Left out when the GPU has no memory of its own.",
        ["gpu.vram.shared_bytes"] = "System memory the GPU is using because dedicated VRAM is full or not preferred, or because it has no memory of its own (shown in GiB).",
        ["disk.N.active_percent"] = "Percentage of time physical disk N was busy. On Linux N is the disk's name, such as sda. Busy is not the same as slow.",
        ["disk.N.latency_ms"] = "Average time per read or write on physical disk N.",
        ["cpu.temperature_celsius"] = "The processor chip's own sensor. Linux only so far.",
        ["gpu.temperature_celsius"] = "The graphics card's own sensor. Linux only so far.",
        ["secondsAtOrAboveHigh"] = "For percentages: how long the metric stayed at or above 90%.",
        ["events"] = "Everything SystemTrace collected from the system's logs during the recording (and, if it ended without stopping, up to an hour after, when a crash is logged at the next boot).",
        ["programs"] = "Each program's use over the recording, all its processes together, from readings every 5 seconds of the busiest programs. CPU percentages are shares of the whole processor (as Task Manager shows them). Averages count 0 for readings where the program wasn't among the busiest, so small averages are approximate. Memory is the private working set; GPU is the busiest engine type the program used.",
        ["crash.secondsBeforeDetection"] = "From the last sample until the system recorded the crash after restarting. The failure itself happened in that gap.",
    };
}

public sealed record RecordingExport(
    int SchemaVersion,
    string Kind,
    DateTimeOffset GeneratedAt,
    string ToolVersion,
    string Title,
    DateTimeOffset? FirstSample,
    DateTimeOffset? LastSample,
    double IntervalSeconds,
    ExportedSession? Recording,
    ExportedCrash? Crash,
    ExportedHardware? Hardware,
    IReadOnlyDictionary<string, string> Definitions,
    IReadOnlyList<ExportedMetric> Metrics,
    IReadOnlyList<DiagnosticEvent> Events,
    IReadOnlyList<UserNote> Notes,
    IReadOnlyList<string> Columns,
    IReadOnlyList<ExportedSample> Samples)
{
    /// <summary>Whether personal details were hidden.</summary>
    public bool Redacted { get; init; }

    /// <summary>Each program's CPU, memory, disk and GPU use over the recording, highest average CPU first.</summary>
    public IReadOnlyList<ProcessSummary> Programs { get; init; } = [];
}

public sealed record ExportedSession(long Id, DateTimeOffset StartedAt, DateTimeOffset? StoppedAt, bool StoppedCleanly, double IntervalSeconds);

public sealed record ExportedCrash(DateTimeOffset DetectedAt, string? Description, DateTimeOffset LastSampleAt, double SecondsBeforeDetection);

/// <param name="Total">The metric's maximum possible value when known, e.g. total VRAM.</param>
public sealed record ExportedMetric(
    string Name, string Label, string Unit, double Min, double Average, double Max, DateTimeOffset PeakAt, double? Total, double? SecondsAtOrAboveHigh);

public sealed record ExportedSample(DateTimeOffset Time, IReadOnlyList<double?> Values);

public sealed record ExportedHardware(
    string? Model,
    string? OperatingSystem,
    string? Cpu,
    int LogicalProcessors,
    double? MemoryGiB,
    IReadOnlyList<ExportedMemoryModule> MemoryModules,
    IReadOnlyList<ExportedGpu> Gpus,
    IReadOnlyList<ExportedDisk> Disks);

public sealed record ExportedMemoryModule(string? Slot, string? Type, double? CapacityGiB, uint? SpeedMts, string? PartNumber);

public sealed record ExportedGpu(string? Name, double? VramGiB, string? Driver);

public sealed record ExportedDisk(int Number, string? Model, double? SizeGiB, IReadOnlyList<string> DriveLetters)
{
    /// <summary>What Linux calls it, as in the metric names; null on Windows.</summary>
    public string? Name { get; init; }
}
