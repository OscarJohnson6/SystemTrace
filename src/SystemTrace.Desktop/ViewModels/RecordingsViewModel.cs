using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using SystemTrace.Core.Analysis;
using SystemTrace.Core.Models;
using SystemTrace.Storage;

namespace SystemTrace.Desktop.ViewModels;

public sealed record SessionItem(long Id, string Title, string Detail, RecordingSession Session);

/// <param name="Values">Already downsampled to at most a few hundred points.</param>
/// <param name="Maximum">The chart's top value: 100 for percentages, a bit above the peak otherwise.</param>
public sealed record MetricChartItem(string Label, string Stats, IReadOnlyList<double> Values, double Maximum, IBrush Stroke, string StartLabel, string EndLabel);

public sealed record SummaryRow(string Label, string Min, string Average, string Peak, string PeakAt, string High);

/// <summary>
/// The Recordings tab: a list of recording sessions, and charts plus a summary table for whatever is
/// selected, either a whole session or the minutes before a crash.
/// </summary>
public sealed partial class RecordingsViewModel(string historyPath) : ObservableObject
{
    // Roughly one point per horizontal pixel of a chart; more would just be drawn on top of each other.
    private const int MaxChartPoints = 600;

    // Shown as charts; the rest (available memory, shared GPU memory, 3D engine) only in the table.
    private static readonly HashSet<string> ChartedMetrics =
        [MetricNames.CpuTotal, MetricNames.CpuBusiestCore, MetricNames.MemoryUsed, MetricNames.GpuUtilization, MetricNames.GpuDedicatedMemory];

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
            using var store = HistoryStore.Open(historyPath);
            return store.GetRecordingSessions();
        });

        var selectedId = SelectedSession?.Id;
        Sessions.Clear();
        foreach (var session in sessions.OrderByDescending(s => s.StartedAt))
        {
            var length = (session.StoppedAt ?? session.StartedAt + (session.Interval * session.SampleCount)) - session.StartedAt;
            var end = session.StoppedAt is null ? "ended without stopping" : "stopped normally";
            Sessions.Add(new SessionItem(
                session.Id,
                $"#{session.Id}  {Format(session.StartedAt)}",
                string.Create(CultureInfo.InvariantCulture, $"{Duration(length)}, {session.SampleCount} samples, {end}"),
                session));
        }

        HasSessions = Sessions.Count > 0;
        _showingCrash = true; // Restoring the selection must not reload the view.
        SelectedSession = Sessions.FirstOrDefault(s => s.Id == selectedId);
        _showingCrash = false;
    }

    public async Task ShowSessionAsync(RecordingSession session)
    {
        var (samples, hardware) = await Task.Run(() =>
        {
            using var store = HistoryStore.Open(historyPath);
            return (store.GetSamples(session.StartedAt, session.StoppedAt ?? DateTimeOffset.MaxValue), HardwareAt(store, session.StartedAt));
        });

        Heading = $"Recording #{session.Id}, {Format(session.StartedAt)}";
        Subheading = samples.Count == 0
            ? "No samples are kept for this recording (samples older than 24 hours are deleted)."
            : $"{samples.Count} samples, one every {session.Interval.TotalSeconds:0} s."
              + (session.StoppedAt is null ? " This recording ended without stopping, as it would if the PC crashed or lost power." : string.Empty);
        Show(samples, session.Interval, hardware);
    }

    /// <summary>
    /// The configuration snapshot that describes the hardware during a recording: the last one taken
    /// before it started (or the first one after, if none was). Used to name disks and give totals.
    /// </summary>
    private static ConfigurationSnapshot? HardwareAt(HistoryStore store, DateTimeOffset time)
    {
        var snapshots = store.GetSnapshots();
        var entry = snapshots.LastOrDefault(s => s.TakenAt <= time) ?? snapshots.FirstOrDefault();
        return entry is null ? null : store.LoadSnapshot(entry.Id);
    }

    /// <summary>Shows the minutes recorded before a crash Windows detected at <paramref name="detectedAt"/>.</summary>
    public async Task ShowCrashAsync(DateTimeOffset detectedAt, string crashDescription)
    {
        var (context, interval, hardware) = await Task.Run(() =>
        {
            using var store = HistoryStore.Open(historyPath);
            var (from, to) = CrashContext.QueryRange(detectedAt);
            var sessions = store.GetRecordingSessions();
            var found = CrashContext.Find(detectedAt, store.GetSamples(from, to), sessions);
            var session = found is null ? null : sessions.LastOrDefault(s => s.StartedAt <= found.LastSampleAt);
            return (found, session?.Interval ?? TimeSpan.FromSeconds(1), HardwareAt(store, from));
        });

        _showingCrash = true;
        SelectedSession = null;
        _showingCrash = false;

        Heading = $"Before the {crashDescription.ToLowerInvariant()} recorded at {Format(detectedAt)}";
        if (context is null)
        {
            Subheading = "Nothing was recorded in the hour before this incident.";
            Show([], interval, hardware);
            return;
        }

        Subheading = $"The last {CrashContext.Window.TotalMinutes:0} minutes recorded. The last sample was at {context.LastSampleAt.LocalDateTime:HH:mm:ss}, "
            + $"{Duration(context.GapBeforeDetection)} before Windows recorded the incident after restarting. "
            + (context.EndedUnexpectedly
                ? "The recording ended without stopping, consistent with the PC going down; up to 10 seconds before that may not have been saved."
                : "The recording was stopped normally before the incident, so these samples may not show the moments leading up to it.");
        Show(context.Samples, interval, hardware);
    }

    private void Show(IReadOnlyList<MetricSample> samples, TimeSpan interval, ConfigurationSnapshot? hardware)
    {
        Charts.Clear();
        Summary.Clear();
        HasData = samples.Count > 0;
        if (!HasData)
        {
            return;
        }

        var summaries = RecordingAnalysis.Summarize(samples, interval);
        var start = samples[0].Timestamp.LocalDateTime.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        var end = samples[^1].Timestamp.LocalDateTime.ToString("HH:mm:ss", CultureInfo.InvariantCulture);

        var colorIndex = 0;
        foreach (var m in summaries.Where(m => ChartedMetrics.Contains(m.Metric) || m.Metric.StartsWith("disk.", StringComparison.Ordinal)))
        {
            var values = RecordingAnalysis.Downsample(RecordingAnalysis.Series(samples, m.Metric), MaxChartPoints);
            var context = MetricContext.Describe(m, hardware);

            // With a known total (VRAM), the chart's top is the total, so a line at the top means full.
            var maximum = m.Display.IsPercent ? 100 : context.Total ?? Math.Max(m.Max * 1.15, 1);
            Charts.Add(new MetricChartItem(context.Label, context.Stats, values, maximum, Palette[colorIndex++ % Palette.Length], start, end));
        }

        foreach (var m in summaries)
        {
            Summary.Add(new SummaryRow(
                MetricContext.Describe(m, hardware).Label,
                Value(m.Min, m.Display),
                Value(m.Average, m.Display),
                Value(m.Max, m.Display),
                m.MaxAt.LocalDateTime.ToString("HH:mm:ss", CultureInfo.InvariantCulture),
                m.Display.IsPercent ? Duration(m.TimeAtOrAboveHigh) : "-"));
        }
    }

    private static string Value(double value, MetricDisplay display) => MetricContext.Value(value, display);

    private static string Format(DateTimeOffset time) =>
        time.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    private static string Duration(TimeSpan span) =>
        span.TotalHours >= 1 ? string.Create(CultureInfo.InvariantCulture, $"{(int)span.TotalHours} h {span.Minutes} min")
        : span.TotalMinutes >= 1 ? string.Create(CultureInfo.InvariantCulture, $"{span.Minutes} min {span.Seconds} s")
        : string.Create(CultureInfo.InvariantCulture, $"{span.Seconds} s");
}
