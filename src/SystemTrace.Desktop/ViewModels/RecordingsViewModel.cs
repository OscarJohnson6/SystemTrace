using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SystemTrace.Core;
using SystemTrace.Core.Analysis;
using SystemTrace.Core.Models;
using SystemTrace.Services;
using SystemTrace.Storage;

namespace SystemTrace.Desktop.ViewModels;

/// <param name="canDelete">False for the recording that's still running.</param>
public sealed partial class SessionItem(string title, string detail, RecordingSession session, bool canDelete) : ObservableObject
{
    public long Id => Session.Id;

    public string Title { get; } = title;

    public string Detail { get; } = detail;

    public RecordingSession Session { get; } = session;

    /// <summary>The X was clicked: the row asks before deleting, since a recording can't be collected again.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OffersDelete))]
    public partial bool IsConfirmingDelete { get; set; }

    public bool OffersDelete => canDelete && !IsConfirmingDelete;
}

/// <param name="Values">Already downsampled to at most a few hundred points.</param>
/// <param name="Maximum">The chart's top value: 100 for percentages, a bit above the peak otherwise.</param>
public sealed record MetricChartItem(string Label, string Stats, IReadOnlyList<double> Values, double Maximum, IBrush Stroke, string StartLabel, string EndLabel);

public sealed record SummaryRow(string Label, string Min, string Average, string Peak, string PeakAt, string High);

/// <summary>
/// The Recordings tab: starting and stopping live recording, a list of recording sessions, and charts plus
/// a summary table for whatever is selected, either a whole session or the minutes before a crash.
/// </summary>
public sealed partial class RecordingsViewModel : ObservableObject, IExportSource, IDisposable
{
    private readonly string historyPath;

    /// <param name="createRecorder">Tests pass one with made-up sensors; null records this PC, where that's supported.</param>
    public RecordingsViewModel(string historyPath, Func<IProgress<RecorderStatus>, Recorder?>? createRecorder = null)
    {
        this.historyPath = historyPath;

        // Progress<T> captures the UI thread here, so the recorder's reports (made on its background
        // thread) arrive on the UI thread, where bound properties can be updated.
        _recorder = (createRecorder ?? RecorderForThisPc)(new Progress<RecorderStatus>(ShowRecorderStatus));
        if (_recorder is not null)
        {
            CanRecord = true;
            RecordingStatus = "Not recording. Records CPU, memory, disk and GPU load every second, so the minutes "
                + "before a crash or freeze can be examined afterwards. Recordings are kept until you delete them.";
        }
        else
        {
            RecordingStatus = "Live recording is not implemented on this platform yet.";
        }
    }

    private Recorder? RecorderForThisPc(IProgress<RecorderStatus> progress)
    {
        if (PlatformServices.Current.CreateMetricSource() is not { } probe)
        {
            return null;
        }

        probe.Dispose();
        return new Recorder(historyPath, () => PlatformServices.Current.CreateMetricSource()!, progress, createProcessSource: PlatformServices.Current.CreateProcessSource);
    }

    // ---- Live recording ----

    private readonly Recorder? _recorder;

    [ObservableProperty]
    public partial bool CanRecord { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStartRecording))]
    public partial bool IsRecording { get; set; }

    public bool CanStartRecording => CanRecord && !IsRecording;

    [ObservableProperty]
    public partial string RecordingStatus { get; set; } = string.Empty;

    [RelayCommand]
    private void StartRecording()
    {
        _recorder?.Start();
        IsRecording = true;
    }

    [RelayCommand]
    private async Task StopRecordingAsync()
    {
        if (_recorder is not null)
        {
            RecordingStatus = "Stopping and saving the remaining samples...";
            await _recorder.StopAsync();
        }
    }

    /// <summary>Called when the app closes: stops recording and saves what's buffered, so the end of a recording isn't lost.</summary>
    public void Dispose() => _recorder?.Dispose();

    private void ShowRecorderStatus(RecorderStatus status)
    {
        var ended = IsRecording && !status.IsRecording;
        IsRecording = status.IsRecording;
        _ = ended ? FinishFollowingAsync() : status.IsRecording ? FollowAsync(status) : Task.CompletedTask;
        if (status.StartedAt is not { } started)
        {
            return;
        }

        // "Verified" counts come from reading the database back, not from what the recorder believes it wrote.
        if (status.IsRecording)
        {
            var elapsed = DateTimeOffset.Now - started;
            var saved = status.LastSavedAt is { } at
                ? $" {status.VerifiedSaved} verified on disk as of {at.LocalDateTime:HH:mm:ss}."
                : " Not saved yet (saves every 10 s).";
            RecordingStatus = $"Recording #{status.SessionId} since {started.LocalDateTime:HH:mm:ss}: {status.SampleCount} samples over {Duration(elapsed)}.{saved}"
                + (status.Latest is { } latest ? $"{Environment.NewLine}Latest: {DescribeSample(latest)}" : string.Empty);
        }
        else
        {
            var stopped = status.StoppedAt ?? DateTimeOffset.Now;
            RecordingStatus = (status.Error is null ? "Stopped." : $"Stopped because of an error: {status.Error}")
                + (status.SessionId is null ? string.Empty : $" Recording #{status.SessionId} has {status.SampleCount} samples from {started.LocalDateTime:HH:mm:ss} to {stopped.LocalDateTime:HH:mm:ss}"
                + $" ({Duration(stopped - started)}); {status.VerifiedSaved} verified in {DisplayPath.Shorten(status.DatabasePath)}.");
        }
    }

    // A short human summary of one sample; absent metrics are simply left out.
    private static string DescribeSample(IReadOnlyDictionary<string, double> values)
    {
        var parts = new List<string>();
        void Percent(string label, string metric)
        {
            if (values.TryGetValue(metric, out var value))
            {
                parts.Add(string.Create(CultureInfo.InvariantCulture, $"{label} {value:0}%"));
            }
        }

        Percent("CPU", MetricNames.CpuTotal);
        Percent("busiest core", MetricNames.CpuBusiestCore);
        Percent("memory", MetricNames.MemoryUsed);
        Percent("GPU", MetricNames.GpuUtilization);
        if (values.TryGetValue(MetricNames.GpuDedicatedMemory, out var vram) && vram > 0)
        {
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"VRAM {vram / (1024.0 * 1024 * 1024):0.0} GiB"));
        }

        var busiestDisk = values.Where(kv => kv.Key.StartsWith("disk.", StringComparison.Ordinal) && kv.Key.EndsWith(".active_percent", StringComparison.Ordinal))
            .OrderByDescending(kv => kv.Value)
            .FirstOrDefault();
        if (busiestDisk.Key is not null)
        {
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"busiest disk {busiestDisk.Value:0}% active"));
        }

        return parts.Count == 0 ? "no metrics available" : string.Join(", ", parts);
    }

    // ---- Export ----

    // What is being shown, so Export writes exactly that: a whole session, or the minutes before a crash.
    private RecordingExportRequest? _shown;

    /// <summary>Something is shown that can be exported.</summary>
    [ObservableProperty]
    public partial bool CanExport { get; set; }

    public string ExportNoun => "recording";

    public string ExportDescription =>
        "The recording shown: every sample at full resolution, min, average and peak per metric, the hardware it ran on, and "
        + "anything the system logged meanwhile. Useful for comparing how hard different programs push each component.";

    public PreparedExport? PrepareExport() => _shown is not { } request
        ? null
        : new PreparedExport(
            RecordingExporter.DefaultFileName(request),
            async (store, path, hide, cancellationToken) =>
            {
                var result = await RecordingExporter.ExportAsync(store, request, path, hide, cancellationToken);
                return $"Saved {result.SampleCount} samples and {result.EventCount} logged events to {result.Path} ({ByteSize.Text(result.Bytes)}).";
            });

    // Roughly one point per horizontal pixel of a chart; more would just be drawn on top of each other.
    private const int MaxChartPoints = 600;

    // Shown as charts; the rest (available memory, shared GPU memory, 3D engine) only in the table.
    private static readonly HashSet<string> ChartedMetrics =
        [MetricNames.CpuTotal, MetricNames.CpuBusiestCore, MetricNames.MemoryUsed, MetricNames.GpuUtilization, MetricNames.GpuDedicatedMemory,
         MetricNames.CpuTemperature, MetricNames.GpuTemperature];

    private static readonly IBrush[] Palette = new[] { "#4F6BED", "#0099BC", "#8764B8", "#D13438", "#E8912D", "#498205", "#C239B3", "#7A7574" }
        .Select(hex => (IBrush)new SolidColorBrush(Color.Parse(hex)))
        .ToArray();

    // Set while a crash view is being shown, so selecting it in the list doesn't immediately replace it.
    private bool _showingCrash;

    public ObservableCollection<SessionItem> Sessions { get; } = [];

    public ObservableCollection<MetricChartItem> Charts { get; } = [];

    public ObservableCollection<SummaryRow> Summary { get; } = [];

    [ObservableProperty]
    public partial SessionItem? SelectedSession { get; set; }

    [ObservableProperty]
    public partial string Heading { get; set; } = "Recordings";

    [ObservableProperty]
    public partial string Subheading { get; set; } = "Select a recording on the left.";

    [ObservableProperty]
    public partial bool HasData { get; set; }

    [ObservableProperty]
    public partial bool HasSessions { get; set; }

    partial void OnSelectedSessionChanged(SessionItem? value)
    {
        if (value is not null && !_showingCrash)
        {
            _ = ShowSessionAsync(value.Session);
        }
    }

    public async Task LoadSessionsAsync()
    {
        var sessions = await Task.Run(() =>
        {
            using var store = HistoryStore.OpenForReading(historyPath);
            return store.GetRecordingSessions();
        });

        var selectedId = SelectedSession?.Id;
        Sessions.Clear();
        foreach (var session in sessions.OrderByDescending(s => s.StartedAt))
        {
            var length = (session.StoppedAt ?? session.StartedAt + (session.Interval * session.SampleCount)) - session.StartedAt;
            var running = session.Id == _runningId;
            var end = session.StoppedAt is null ? "ended without stopping" : "stopped normally";
            Sessions.Add(new SessionItem(
                $"#{session.Id}  {Format(session.StartedAt)}",
                running ? "Recording now" : string.Create(CultureInfo.InvariantCulture, $"{Duration(length)}, {session.SampleCount} samples, {end}"),
                session,
                canDelete: session.StoppedAt is not null || session.Id != _runningId));
        }

        HasSessions = Sessions.Count > 0;
        _showingCrash = true; // Restoring the selection must not reload the view.
        SelectedSession = Sessions.FirstOrDefault(s => s.Id == selectedId);
        _showingCrash = false;
    }

    [RelayCommand]
    private void AskDelete(SessionItem item)
    {
        foreach (var session in Sessions)
        {
            session.IsConfirmingDelete = session == item;
        }
    }

    [RelayCommand]
    private static void KeepSession(SessionItem item) => item.IsConfirmingDelete = false;

    [RelayCommand]
    private async Task DeleteSessionAsync(SessionItem item)
    {
        try
        {
            await Task.Run(() =>
            {
                using var store = HistoryStore.Open(historyPath);
                store.DeleteRecording(item.Id);
            });
        }
#pragma warning disable CA1031 // The UI boundary: any failure is shown to the user instead of crashing the app.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            item.IsConfirmingDelete = false;
            RecordingStatus = $"Could not delete recording #{item.Id}: {ProgramFile.Describe(ex)}";
            return;
        }

        await ShowNothingAsync();
        Heading = $"Recording #{item.Id} was deleted";
    }

    /// <summary>After deleting recordings. What's shown may have been one, also as the minutes before a crash.</summary>
    public async Task ShowNothingAsync()
    {
        _shown = null;
        _displayedId = null;
        CanExport = false;
        SelectedSession = null;
        Heading = "Recordings";
        Subheading = "Select a recording on the left.";
        Show([], TimeSpan.FromSeconds(1), null);
        ShowProcesses([]);
        await LoadSessionsAsync();
    }

    public async Task ShowSessionAsync(RecordingSession session)
    {
        var (samples, hardware, processes) = await Task.Run(() =>
        {
            using var store = HistoryStore.OpenForReading(historyPath);
            var to = session.StoppedAt ?? DateTimeOffset.MaxValue;
            return (store.GetSamples(session.StartedAt, to), RecordingExporter.HardwareAt(store, session.StartedAt), store.GetProcessSamples(session.StartedAt, to));
        });

        if (session.Id == _runningId)
        {
            // Read again from the start by the next redraw.
            (_saved, _savedProcesses, _displayedId, _displayedHardware, _lastDrawn) = ([], [], session.Id, hardware, DateTimeOffset.MinValue);
        }

        _displayedId = session.Id;
        _shown = RecordingExportRequest.ForSession(session);
        CanExport = samples.Count > 0;
        Heading = $"Recording #{session.Id}, {Format(session.StartedAt)}";
        Subheading = session.Id == _runningId
            ? LiveInterval is null
                ? samples.Count > 0
                    ? $"Recording now: the first {samples.Count} samples. The rest appears when it stops; turn on auto refresh in Settings to watch it live."
                    : "Recording now. The graphs appear when it stops; turn on auto refresh in Settings to watch them live."
                : "Recording now. The graphs appear with the first samples."
            : samples.Count == 0
            ? session.SampleCount == 0
                ? "Nothing was recorded: it stopped before the first sample."
                : "This recording's samples are gone: versions before 1.4.2 deleted them after 24 hours."
            : $"{samples.Count} samples, one every {session.Interval.TotalSeconds:0} s."
              + (session.StoppedAt is null ? " This recording ended without stopping, as it would if the PC crashed or lost power." : string.Empty);
        Show(samples, session.Interval, hardware);
        ShowProcesses(processes);
    }

    /// <summary>Shows the minutes recorded before a crash Windows detected at <paramref name="detectedAt"/>.</summary>
    public async Task ShowCrashAsync(DateTimeOffset detectedAt, string crashDescription)
    {
        var (context, interval, hardware, processes) = await Task.Run(() =>
        {
            using var store = HistoryStore.OpenForReading(historyPath);
            var (from, to) = CrashContext.QueryRange(detectedAt);
            var sessions = store.GetRecordingSessions();
            var found = CrashContext.Find(detectedAt, store.GetSamples(from, to), sessions);
            var session = found is null ? null : sessions.LastOrDefault(s => s.StartedAt <= found.LastSampleAt);
            var processes = found is null ? [] : store.GetProcessSamples(found.Samples[0].Timestamp, found.LastSampleAt);
            return (found, session?.Interval ?? TimeSpan.FromSeconds(1), RecordingExporter.HardwareAt(store, from), processes);
        });

        _showingCrash = true;
        SelectedSession = null;
        _showingCrash = false;

        _displayedId = null;
        _shown = context is null ? null : RecordingExportRequest.ForCrash(detectedAt, crashDescription, context, interval);
        CanExport = _shown is not null;
        Heading = $"Before the {crashDescription.ToLowerInvariant()} recorded at {Format(detectedAt)}";
        if (context is null)
        {
            Subheading = "Nothing was recorded in the hour before this incident.";
            Show([], interval, hardware);
            ShowProcesses([]);
            return;
        }

        Subheading = $"The last {CrashContext.Window.TotalMinutes:0} minutes recorded. The last sample was at {context.LastSampleAt.LocalDateTime:HH:mm:ss}, "
            + $"{Duration(context.GapBeforeDetection)} before the system recorded the incident after restarting. "
            + (context.EndedUnexpectedly
                ? "The recording ended without stopping, consistent with the PC going down; up to 10 seconds before that may not have been saved."
                : "The recording was stopped normally before the incident, so these samples may not show the moments leading up to it.");
        Show(context.Samples, interval, hardware);
        ShowProcesses(processes);
    }

    private void Show(IReadOnlyList<MetricSample> samples, TimeSpan interval, ConfigurationSnapshot? hardware)
    {
        HasData = samples.Count > 0;
        if (!HasData)
        {
            Charts.Clear();
            Summary.Clear();
            return;
        }

        var charts = new List<MetricChartItem>();
        var rows = new List<SummaryRow>();

        var summaries = RecordingAnalysis.Summarize(samples, interval).Where(m => MetricContext.Applies(m, hardware)).ToList();
        var start = samples[0].Timestamp.LocalDateTime.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        var end = samples[^1].Timestamp.LocalDateTime.ToString("HH:mm:ss", CultureInfo.InvariantCulture);

        var colorIndex = 0;
        foreach (var m in summaries.Where(m => ChartedMetrics.Contains(m.Metric) || m.Metric.StartsWith("disk.", StringComparison.Ordinal)))
        {
            var values = RecordingAnalysis.Downsample(RecordingAnalysis.Series(samples, m.Metric), MaxChartPoints);
            var context = MetricContext.Describe(m, hardware);

            // With a known total (VRAM), the chart's top is the total, so a line at the top means full.
            var maximum = m.Display.IsPercent ? 100 : context.Total ?? Math.Max(m.Max * 1.15, 1);
            charts.Add(new MetricChartItem(context.Label, context.Stats, values, maximum, Palette[colorIndex++ % Palette.Length], start, end));
        }

        foreach (var m in summaries)
        {
            rows.Add(new SummaryRow(
                MetricContext.Describe(m, hardware).Label,
                Value(m.Min, m.Display),
                Value(m.Average, m.Display),
                Value(m.Max, m.Display),
                m.MaxAt.LocalDateTime.ToString("HH:mm:ss", CultureInfo.InvariantCulture),
                m.Display.IsPercent ? Duration(m.TimeAtOrAboveHigh) : "-"));
        }

        Update(Charts, charts);
        Update(Summary, rows);
    }

    private static string Value(double value, MetricDisplay display) => MetricContext.Value(value, display);

    private static string Format(DateTimeOffset time) =>
        time.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    private static string Duration(TimeSpan span) =>
        span.TotalHours >= 1 ? string.Create(CultureInfo.InvariantCulture, $"{(int)span.TotalHours} h {span.Minutes} min")
        : span.TotalMinutes >= 1 ? string.Create(CultureInfo.InvariantCulture, $"{span.Minutes} min {span.Seconds} s")
        : string.Create(CultureInfo.InvariantCulture, $"{span.Seconds} s");

    // ---- Programs ----

    /// <summary>Which programs used the CPU, memory, disk and GPU during what's shown, busiest first.</summary>
    public ObservableCollection<ProcessRow> Processes { get; } = [];

    [ObservableProperty]
    public partial bool HasProcesses { get; set; }

    [ObservableProperty]
    public partial string ProcessesNote { get; set; } = string.Empty;

    // Only when it's in every reading: in older recordings it was listed only while it was busy, which overstates it.
    private static string OwnUsage(List<ProcessSample> samples) =>
        ProcessAnalysis.Summarize(samples).FirstOrDefault(p => p.SeenIn == samples.Count && string.Equals(p.Name, Recorder.OwnName, StringComparison.OrdinalIgnoreCase)) is { } own
            ? string.Create(CultureInfo.InvariantCulture, $" SystemTrace itself used {own.AverageCpuPercent:0.0}% of the CPU on average and {ByteSize.Text(own.PeakPrivateBytes)} of memory at most.")
            : string.Empty;

    private void ShowProcesses(List<ProcessSample> samples)
    {
        var rows = new List<ProcessRow>();
        foreach (var p in ProcessAnalysis.Summarize(samples))
        {
            rows.Add(new ProcessRow(
                p.Name,
                p.AverageCpuPercent,
                p.PeakCpuPercent,
                p.PeakCpuAt.LocalDateTime.ToString("HH:mm:ss", CultureInfo.InvariantCulture),
                p.PeakPrivateBytes,
                p.AverageDiskBytesPerSecond,
                p.AverageGpuPercent,
                p.PeakGpuPercent,
                p.PeakGpuDedicatedBytes));
        }

        Update(Processes, rows);
        HasProcesses = Processes.Count > 0;
        ProcessesNote = HasProcesses
            ? string.Create(CultureInfo.InvariantCulture, $"{samples.Count} readings, one every {Recorder.ProcessInterval.TotalSeconds:0} s. ")
              + "CPU is a share of the whole processor, as in Task Manager. Averages count 0 for readings where a program wasn't among the busiest. Click a header to sort."
              + OwnUsage(samples)
            : "No per-program readings for this recording. Recordings made before this feature (or on a platform without it) only have the totals above.";
    }
}

/// <summary>One program in a recording: typed values for sorting, text for display.</summary>
public sealed record ProcessRow(
    string Name,
    double AverageCpu,
    double PeakCpu,
    string PeakCpuAt,
    long PeakMemory,
    double? AverageDisk,
    double? AverageGpu,
    double? PeakGpu,
    long? PeakVram)
{
    public string AverageCpuText => Percent(AverageCpu);

    public string PeakCpuText => Percent(PeakCpu);

    public string PeakMemoryText => ByteSize.Text(PeakMemory);

    public string AverageDiskText => AverageDisk switch
    {
        null => string.Empty,
        < 1024 => "0",
        { } bytes => $"{ByteSize.Text((long)bytes)}/s",
    };

    public string AverageGpuText => AverageGpu is { } gpu ? Percent(gpu) : string.Empty;

    public string PeakGpuText => PeakGpu is { } gpu ? Percent(gpu) : string.Empty;

    public string PeakVramText => PeakVram is { } vram && vram > 0 ? ByteSize.Text(vram) : string.Empty;

    private static string Percent(double value) => string.Create(CultureInfo.InvariantCulture, $"{value:0.0}%");
}