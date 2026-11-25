using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SystemTrace.Core.Analysis;
using SystemTrace.Core.Models;
using SystemTrace.Services;
using SystemTrace.Storage;

namespace SystemTrace.Desktop.ViewModels;

/// <summary>
/// The dashboard's state. It does what the CLI's "events", "config", "resolve" and "note" commands
/// do and exposes the results as properties the window binds to. It never touches controls, so the
/// same logic could drive a different layout.
/// </summary>
/// <remarks>
/// [ObservableProperty] and [RelayCommand] are CommunityToolkit.Mvvm source generators: they
/// write the INotifyPropertyChanged plumbing and ICommand wrappers at compile time.
/// </remarks>
public sealed partial class DashboardViewModel : ObservableObject, IDisposable
{
    private const int MaxRecentCrashes = 15;
    private const int MaxRecurringEvents = 12;
    private const double ChartHeight = 110;

    // Fixed stacking order and colors, so a category looks the same in every bar and every refresh.
    // Mid-tone colors that read on both the light and the dark background.
    private static readonly (string Name, IBrush Brush)[] IncidentCategories =
    [
        (CrashKindText.Describe(CrashKind.KernelCrash), Brush("#D13438")),
        (CrashKindText.Describe(CrashKind.UnexplainedShutdown), Brush("#E8912D")),
        (CrashKindText.Describe(CrashKind.ForcedPowerOff), Brush("#8764B8")),
    ];

    private static readonly (string Name, IBrush Brush)[] EventCategories =
    [
        (EventKindText.Describe(EventKind.HardwareError), Brush("#D13438")),
        (EventKindText.Describe(EventKind.DisplayDriverRecovery), Brush("#E8912D")),
        (EventKindText.Describe(EventKind.ApplicationCrash), Brush("#C239B3")),
        (EventKindText.Describe(EventKind.ServiceFailure), Brush("#0099BC")),
        (EventKindText.Describe(EventKind.UpdateFailure), Brush("#4F6BED")),
        (EventKindText.Describe(EventKind.TracingSessionFailure), Brush("#7A7574")),
    ];

    private readonly string _historyPath;

    // Set after construction, so choosing the initial window doesn't start a refresh by itself.
    private readonly bool _initialized;

    // The last loaded data, so toggling "Show resolved" re-renders without re-reading the logs.
    private EventOverview? _overview;

    // Crashes (by detection time) with a live recording that ended in the hour before them.
    private HashSet<DateTimeOffset> _crashesWithRecording = [];

    /// <summary>The Recordings tab.</summary>
    public RecordingsViewModel Recordings { get; }

    /// <summary>0 = Dashboard, 1 = Recordings. Bound to the TabControl so commands can switch tabs.</summary>
    [ObservableProperty]
    public partial int SelectedTab { get; set; }

    [RelayCommand]
    private async Task ShowCrashRecordingAsync(CrashItem crash)
    {
        SelectedTab = 1;
        await Recordings.ShowCrashAsync(crash.DetectedAt, crash.Kind);
    }

    // Runs on the refresh's background thread: one indexed range query per crash.
    private static HashSet<DateTimeOffset> CrashesWithRecording(HistoryStore store, EventOverview? overview)
    {
        var result = new HashSet<DateTimeOffset>();
        if (overview is null || store.CountSamples() == 0)
        {
            return result;
        }

        var sessions = store.GetRecordingSessions();
        foreach (var crash in overview.Analysis.Crashes)
        {
            var (from, to) = CrashContext.QueryRange(crash.DetectedAt);
            if (CrashContext.Find(crash.DetectedAt, store.GetSamples(from, to), sessions) is not null)
            {
                result.Add(crash.DetectedAt);
            }
        }

        return result;
    }

    public DashboardViewModel(string historyPath)
    {
        _historyPath = historyPath;
        Recordings = new RecordingsViewModel(historyPath);
        SelectedWindow = WindowOptions[1];
        ResetNoteForm();

        // Progress<T> captures the UI thread here, so the recorder's reports (made on its background
        // thread) arrive on the UI thread, where bound properties can be updated.
        if (PlatformServices.CreateMetricSource() is { } probe)
        {
            probe.Dispose();
            _recorder = new Recorder(historyPath, () => PlatformServices.CreateMetricSource()!, new Progress<RecorderStatus>(ShowRecorderStatus));
            CanRecord = true;
            RecordingStatus = "Not recording. Records CPU, memory, disk and GPU load every second and keeps the last "
                + $"{Recorder.Retention.TotalHours:0} hours, so the minutes before a crash or freeze can be examined afterwards.";
        }
        else
        {
            RecordingStatus = "Live recording is not implemented on this platform yet.";
        }

        _initialized = true;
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
        // A recording just ended: list it on the Recordings tab.
        if (IsRecording && !status.IsRecording)
        {
            _ = Recordings.LoadSessionsAsync();
        }

        IsRecording = status.IsRecording;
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
            RecordingStatus = $"Recording since {started.LocalDateTime:HH:mm:ss}: {status.SampleCount} samples over {Duration(elapsed)}.{saved}"
                + (status.Latest is { } latest ? $"{Environment.NewLine}Latest: {DescribeSample(latest)}" : string.Empty);
        }
        else
        {
            var stopped = status.StoppedAt ?? DateTimeOffset.Now;
            RecordingStatus = (status.Error is null ? "Stopped." : $"Stopped because of an error: {status.Error}")
                + $" Recorded {status.SampleCount} samples from {started.LocalDateTime:HH:mm:ss} to {stopped.LocalDateTime:HH:mm:ss}"
                + $" ({Duration(stopped - started)}); {status.VerifiedSaved} verified in {status.DatabasePath}."
                + $" Samples are kept for {Recorder.Retention.TotalHours:0} hours.";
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
        if (values.TryGetValue(MetricNames.GpuDedicatedMemory, out var vram))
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

    private static string Duration(TimeSpan span) =>
        span.TotalHours >= 1
            ? string.Create(CultureInfo.InvariantCulture, $"{(int)span.TotalHours} h {span.Minutes} min")
            : string.Create(CultureInfo.InvariantCulture, $"{span.Minutes} min {span.Seconds} s");

    public IReadOnlyList<WindowOption> WindowOptions { get; } =
    [
        new("Last 7 days", "7d"),
        new("Last 30 days", "30d"),
        new("Last 90 days", "90d"),
        new("All history", "all"),
        new("Custom range...", WindowOption.Custom),
    ];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCustomRange), nameof(IsPresetRange))]
    public partial WindowOption SelectedWindow { get; set; }

    /// <summary>Passed and failed hardware tests (memory tests), newest first.</summary>
    public ObservableCollection<TestItem> HardwareTests { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDumpsOrTests))]
    public partial bool HasHardwareTests { get; set; }

    /// <summary>Crash dump files on disk, matched to their crashes, and crashes whose dump is gone.</summary>
    public ObservableCollection<DumpItem> CrashDumps { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDumpsOrTests))]
    public partial bool HasCrashDumps { get; set; }

    /// <summary>The "Crash dumps and tests" card only appears when there's something to list.</summary>
    public bool HasDumpsOrTests => HasCrashDumps || HasHardwareTests;

    // The dump files found by the last refresh; matched to crashes whenever the overview is shown.
    private IReadOnlyList<DumpFile> _dumpFiles = [];

    [ObservableProperty]
    public partial bool ShowResolved { get; set; }

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    public partial string Status { get; set; } = "Starting...";

    [ObservableProperty]
    public partial string Summary { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool HasAttention { get; set; }

    [ObservableProperty]
    public partial bool HasCrashes { get; set; }

    /// <summary>Recurred findings first, then unresolved crash findings (and resolved ones when shown).</summary>
    public ObservableCollection<FindingItem> Attention { get; } = [];

    public ObservableCollection<CrashItem> RecentCrashes { get; } = [];

    public ObservableCollection<FindingItem> RecurringEvents { get; } = [];

    public ObservableCollection<ConfigurationLine> Configuration { get; } = [];

    public ObservableCollection<NoteItem> Notes { get; } = [];

    // ---- Charts ----

    [ObservableProperty]
    public partial string IncidentChartTitle { get; set; } = "Crashes and unexpected shutdowns";

    [ObservableProperty]
    public partial string EventChartTitle { get; set; } = "Other recorded errors";

    public ObservableCollection<ChartBar> IncidentBars { get; } = [];

    public ObservableCollection<LegendItem> IncidentLegend { get; } = [];

    public ObservableCollection<ChartBar> EventBars { get; } = [];

    public ObservableCollection<LegendItem> EventLegend { get; } = [];

    // ---- Resolve dialog ----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsResolveOpen))]
    public partial FindingItem? ResolveTarget { get; set; }

    public bool IsResolveOpen => ResolveTarget is not null;

    /// <summary>
    /// When it was dealt with, typed like the CLI's --at: "2026-11-08", "2026-11-08 14:30", "3d" or "now".
    /// A text field rather than a date picker: the picker changed its date when the mouse wheel
    /// passed over it while scrolling the page, which would silently record the wrong date.
    /// </summary>
    [ObservableProperty]
    public partial string ResolveWhen { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ResolveNote { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? ResolveError { get; set; }

    // ---- Note form ----

    /// <summary>When the change happened, in the same formats as <see cref="ResolveWhen"/>.</summary>
    [ObservableProperty]
    public partial string NoteWhen { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string NoteText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? NoteError { get; set; }

    // Called by the generated SelectedWindow setter whenever the user picks a different window.
    // Picking "Custom range..." shows the start/end fields instead; the refresh waits for Apply.
    partial void OnSelectedWindowChanged(WindowOption value)
    {
        if (_initialized && !value.IsCustom && RefreshCommand.CanExecute(null))
        {
            _ = RefreshCommand.ExecuteAsync(null);
        }
    }

    partial void OnShowResolvedChanged(bool value)
    {
        if (_overview is not null)
        {
            ShowOverview(_overview);
        }
    }

    [RelayCommand]
    private async Task RefreshAsync(CancellationToken cancellationToken)
    {
        IsBusy = true;
        Status = "Reading system logs and hardware configuration...";
        try
        {
            var (since, until) = CurrentWindow();

            // All of this blocks (event log, WMI, SQLite), so it runs on a background thread. After the
            // await, execution continues on the UI thread, where it is safe to update bound properties.
            var (overview, snapshot, notes, recorded) = await Task.Run(
                async () =>
                {
                    StorageNotice ??= PlatformServices.StorageRedirectionNotice(_historyPath) ?? string.Empty;
                    using var store = HistoryStore.Open(_historyPath);
                    var overview = await EventOverviewLoader.LoadAsync(store, since, until, cancellationToken);
                    var snapshot = await PlatformServices.CreateConfigurationProvider().GetSnapshotAsync(cancellationToken);
                    store.SaveSnapshotIfChanged(snapshot);
                    _dumpFiles = PlatformServices.ListCrashDumps() ?? [];
                    return (overview, snapshot, store.GetNotes(), CrashesWithRecording(store, overview));
                },
                cancellationToken);

            _crashesWithRecording = recorded;
            ShowConfiguration(snapshot);
            await Recordings.LoadSessionsAsync();
            Replace(Notes, notes.OrderByDescending(n => n.At).Select(n => new NoteItem($"#{n.Id}", Format(n.At), n.Text)));
            _overview = overview;
            if (overview is null)
            {
                Summary = "Event collection is not implemented on this platform yet.";
                Status = "Configuration only.";
                return;
            }

            ShowOverview(overview);
            Status = $"Updated {Format(DateTimeOffset.Now)}. History: {_historyPath}";
        }
#pragma warning disable CA1031 // The UI boundary: any failure is shown to the user instead of crashing the app.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Status = $"Refresh failed: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    // ---- Resolving ----

    [RelayCommand]
    private void BeginResolve(FindingItem item)
    {
        ResolveTarget = item;
        ResolveAsIgnore = false;
        ResolveWhen = NowText();
        ResolveNote = string.Empty;
        ResolveError = null;
    }

    [RelayCommand]
    private void CancelResolve() => ResolveTarget = null;

    [RelayCommand]
    private async Task ConfirmResolveAsync()
    {
        if (ResolveTarget is not { } target)
        {
            return;
        }

        // Ignoring has no "as of" date: it hides every occurrence, past and future.
        var at = DateTimeOffset.Now;
        if (!ResolveAsIgnore && !SinceParser.TryParsePointInTime(ResolveWhen, DateTimeOffset.Now, out at))
        {
            ResolveError = WhenFormatHelp;
            return;
        }

        var note = string.IsNullOrWhiteSpace(ResolveNote) ? null : ResolveNote.Trim();
        var resolution = new FindingResolution(target.Key, at, note)
        {
            Kind = ResolveAsIgnore ? ResolutionKind.Ignored : ResolutionKind.Resolved,
        };
        if (!await TryWriteAsync(store => store.SetResolution(resolution)))
        {
            return;
        }

        ResolveTarget = null;
        await RefreshCommand.ExecuteAsync(null);

        if (resolution.Kind == ResolutionKind.Ignored)
        {
            Status = $"Ignoring [{target.ShortId}]. It's still collected and charted, but hidden and never flagged. \"Show resolved and ignored\" lists it again.";
            return;
        }

        // Say immediately whether it has already happened again since the chosen date.
        var updated = _overview?.Findings.FirstOrDefault(f => f.Key == target.Key);
        Status = updated?.State == FindingState.Recurred
            ? $"Resolved [{target.ShortId}], but it has occurred {updated.CountSinceResolved} time(s) since {Format(at)}, so it is flagged RECURRED."
            : $"Resolved [{target.ShortId}] as of {Format(at)}. Older occurrences are hidden; if it happens again it will be flagged RECURRED.";
    }

    /// <summary>The dialog's choice: false = "Fixed it" (resolve as of a date), true = "Ignore it" (known and harmless).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ResolveAsFixed), nameof(ResolveConfirmLabel))]
    public partial bool ResolveAsIgnore { get; set; }

    /// <summary>The opposite of <see cref="ResolveAsIgnore"/>, so each radio button can bind to its own true/false.</summary>
    public bool ResolveAsFixed
    {
        get => !ResolveAsIgnore;
        set => ResolveAsIgnore = !value;
    }

    public string ResolveConfirmLabel => ResolveAsIgnore ? "Ignore" : "Resolve";

    [RelayCommand]
    private async Task UnresolveAsync(FindingItem item)
    {
        if (await TryWriteAsync(store => store.RemoveResolution(item.Key)))
        {
            await RefreshCommand.ExecuteAsync(null);
            Status = $"[{item.ShortId}] is active again.";
        }
    }

    // ---- Notes ----

    [RelayCommand]
    private async Task AddNoteAsync()
    {
        if (string.IsNullOrWhiteSpace(NoteText))
        {
            NoteError = "Describe what changed, e.g. \"Disabled XMP, RAM now 2133\".";
            return;
        }

        if (!SinceParser.TryParsePointInTime(NoteWhen, DateTimeOffset.Now, out var at))
        {
            NoteError = WhenFormatHelp;
            return;
        }

        var text = NoteText.Trim();
        UserNote? saved = null;
        if (await TryWriteAsync(store => saved = store.AddNote(at, text)))
        {
            ResetNoteForm();
            await RefreshCommand.ExecuteAsync(null);
            Status = $"Saved note #{saved!.Id}. Compare before and after it with: systemtrace compare {saved.Id}";
        }
    }

    private void ResetNoteForm()
    {
        NoteWhen = NowText();
        NoteText = string.Empty;
        NoteError = null;
    }

    // Writes are quick, but SQLite is still I/O: keep it off the UI thread like everything else.
    private async Task<bool> TryWriteAsync(Action<HistoryStore> write)
    {
        try
        {
            await Task.Run(() =>
            {
                using var store = HistoryStore.Open(_historyPath);
                write(store);
            });
            return true;
        }
#pragma warning disable CA1031 // The UI boundary: any failure is shown to the user instead of crashing the app.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Status = $"Could not save: {ex.Message}";
            return false;
        }
    }

    private const string WhenFormatHelp =
        "Use a date like 2026-11-08, a date and time like 2026-11-08 14:30, 3d for three days ago, or now.";

    // Prefilled in the exact format the parser reads back, so an untouched field always works.
    private static string NowText() =>
        DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    // ---- Presentation ----

    private void ShowOverview(EventOverview overview)
    {
        var crashes = overview.Analysis.Crashes;
        var byKind = crashes.GroupBy(c => c.Kind).OrderBy(g => g.Key).Select(g => CrashKindText.Count(g.Key, g.Count()));
        var unread = overview.Sources.Where(s => s.Status != EventSourceStatus.Read).Select(s => s.Source).ToList();
        Summary = (crashes.Count == 0 ? "No crashes or unexpected shutdowns" : string.Join(", ", byKind))
            + $" {WindowDescription(overview)}."
            + (unread.Count == 0 ? string.Empty : $" Could not read: {string.Join(", ", unread)}.");

        var findings = overview.Findings;
        bool Visible(Finding f) => ShowResolved || f.State is not (FindingState.Resolved or FindingState.Ignored);

        Replace(HardwareTests, overview.Analysis.HardwareTests.Select(e => new TestItem(
            Format(e.Timestamp),
            e.Test!.TestName,
            e.Test.Outcome switch
            {
                TestOutcome.Passed => "Passed",
                TestOutcome.Failed => "Failed",
                _ => e.Test.FoundErrors ? "Stopped after finding errors" : "Stopped",
            },
            e.Test.Summary,
            e.Test.FoundErrors)));
        HasHardwareTests = HardwareTests.Count > 0;

        Replace(CrashDumps, DumpMatching.Match(crashes, _dumpFiles).Select(d =>
        {
            var crash = d.Crash?.BugCheck is { } bugCheck ? $"{bugCheck.Signature} {bugCheck.Name}" : null;
            var size = d.SizeBytes is { } bytes ? string.Create(CultureInfo.InvariantCulture, $"{bytes / (1024.0 * 1024):0.0} MB") : null;
            var detail = d.OnDisk
                ? string.Join(", ", new[] { size, crash ?? "no matching crash in this period" }.OfType<string>())
                : $"{crash}: no longer on disk (Windows deletes older dumps)";
            return new DumpItem(Format(d.Time), d.FileName, detail, d.OnDisk);
        }));
        HasCrashDumps = CrashDumps.Count > 0;

        // When each finding occurred, for the "All N dates" lists. Crash findings are made of incidents,
        // event findings of individual events, grouped by the same keys FindingReview uses.
        var occurrences = crashes
            .GroupBy(FindingReview.KeyFor, StringComparer.Ordinal)
            .Select(g => (g.Key, Times: g.Select(c => c.DetectedAt)))
            .Concat(overview.Events
                .GroupBy(FindingReview.KeyFor, StringComparer.Ordinal)
                .Select(g => (g.Key, Times: g.Select(e => e.Timestamp))))
            .Concat(overview.Events
                .Where(e => e.Test is { FoundErrors: true })
                .GroupBy(e => FindingReview.TestKey(e.Test!.TestName), StringComparer.Ordinal)
                .Select(g => (g.Key, Times: g.Select(e => e.Timestamp))))
            .ToDictionary(x => x.Key, x => x.Times.OrderByDescending(t => t).Select(Format).ToList(), StringComparer.Ordinal);
        FindingItem ToItem(Finding f) => ToFindingItem(f, occurrences.GetValueOrDefault(f.Key) ?? []);

        // Recurred first, then failed hardware tests (confirmed evidence), then crashes.
        Replace(Attention, findings
            .Where(f => f.State == FindingState.Recurred)
            .Concat(findings
                .Where(f => f.Key.StartsWith("test:", StringComparison.Ordinal) && f.State != FindingState.Recurred && Visible(f)))
            .Concat(findings
                .Where(f => f.Key.StartsWith("crash:", StringComparison.Ordinal) && f.State != FindingState.Recurred && Visible(f))
                .OrderBy(f => f.State)
                .ThenByDescending(f => f.Count))
            .Select(ToItem));
        HasAttention = Attention.Count > 0;

        // Incidents covered by a resolution are hidden unless asked for, as in the CLI; an ignored finding's are all hidden.
        var byKey = findings.ToDictionary(f => f.Key, StringComparer.Ordinal);
        bool Covered(CrashIncident c) => byKey.GetValueOrDefault(FindingReview.KeyFor(c))?.Resolution is { } r
            && (r.Kind == ResolutionKind.Ignored || c.DetectedAt <= r.ResolvedAt);
        Replace(RecentCrashes, crashes
            .Where(c => ShowResolved || !Covered(c))
            .OrderByDescending(c => c.DetectedAt)
            .Take(MaxRecentCrashes)
            .Select(c => new CrashItem(
                Format(c.DetectedAt),
                Describe(c.Kind),
                c.BugCheck?.ToString(),
                string.Join(Environment.NewLine, c.Notes),
                "Evidence: " + string.Join(", ", c.Evidence.Select(e => $"{ShortProvider(e.Provider)} {e.EventId}")),
                c.DetectedAt,
                _crashesWithRecording.Contains(c.DetectedAt))));
        HasCrashes = RecentCrashes.Count > 0;

        Replace(RecurringEvents, findings
            .Where(f => f.Key.StartsWith("event:", StringComparison.Ordinal) && f.State != FindingState.Recurred && Visible(f))
            .OrderBy(f => f.State)
            .ThenByDescending(f => f.Count)
            .Take(MaxRecurringEvents)
            .Select(ToItem));

        ShowCharts(overview);
    }

    // Two charts because the scales differ wildly: a few crashes a month versus dozens of background errors a day.
    private void ShowCharts(EventOverview overview)
    {
        var now = overview.Until ?? DateTimeOffset.Now;
        var from = overview.Since ?? (overview.Events.Count > 0 ? overview.Events.Min(e => e.Timestamp) : now);
        var granularity = Timeline.ChooseGranularity(now - from);
        var per = granularity switch
        {
            TimelineGranularity.Week => "week",
            TimelineGranularity.Month => "month",
            _ => "day",
        };

        var incidents = Timeline.Build(
            overview.Analysis.Crashes.Select(c => (c.DetectedAt, CrashKindText.Describe(c.Kind))), from, now, granularity);
        var peak = FillChart(IncidentBars, IncidentLegend, incidents, IncidentCategories, granularity);
        IncidentChartTitle = $"Crashes and unexpected shutdowns per {per} (peak {peak})";

        var events = Timeline.Build(
            overview.Events.Where(e => EventAnalyzer.RecurringKinds.Contains(e.Kind)).Select(e => (e.Timestamp, EventKindText.Describe(e.Kind))),
            from,
            now,
            granularity);
        peak = FillChart(EventBars, EventLegend, events, EventCategories, granularity);
        EventChartTitle = $"Other recorded errors per {per} (peak {peak})";
    }

    /// <returns>The tallest bar's total, which the chart's height is scaled to.</returns>
    private static int FillChart(
        ObservableCollection<ChartBar> bars,
        ObservableCollection<LegendItem> legend,
        IReadOnlyList<TimelineBucket> buckets,
        (string Name, IBrush Brush)[] categories,
        TimelineGranularity granularity)
    {
        var peak = Math.Max(1, buckets.Count == 0 ? 0 : buckets.Max(b => b.Total));

        // Label roughly ten bars so the labels never overlap, however many bars there are.
        var labelEvery = Math.Max(1, (int)Math.Ceiling(buckets.Count / 10.0));
        var labelFormat = granularity == TimelineGranularity.Month ? "yyyy-MM" : "MM-dd";

        Replace(bars, buckets.Select((bucket, index) =>
        {
            var present = categories.Where(c => bucket.Counts.GetValueOrDefault(c.Name) > 0).ToList();
            var segments = present
                .Select(c => new ChartSegment(bucket.Counts[c.Name] / (double)peak * ChartHeight, c.Brush))
                .Reverse()
                .ToList();

            var range = granularity == TimelineGranularity.Day
                ? $"{bucket.Start:yyyy-MM-dd}"
                : $"{bucket.Start:yyyy-MM-dd} to {bucket.End.AddDays(-1):yyyy-MM-dd}";
            var tooltip = bucket.Total == 0
                ? $"{range}: none"
                : $"{range}: {bucket.Total}" + string.Concat(present.Select(c => $"{Environment.NewLine}  {c.Name}: {bucket.Counts[c.Name]}"));

            var label = index % labelEvery == 0 ? bucket.Start.ToString(labelFormat, CultureInfo.InvariantCulture) : string.Empty;
            return new ChartBar(label, segments, tooltip);
        }));

        Replace(legend, categories
            .Select(c => new LegendItem(c.Name, c.Brush, buckets.Sum(b => b.Counts.GetValueOrDefault(c.Name))))
            .Where(l => l.Count > 0));

        return buckets.Count == 0 ? 0 : buckets.Max(b => b.Total);
    }

    private void ShowConfiguration(ConfigurationSnapshot snapshot)
    {
        var lines = new List<ConfigurationLine>
        {
            new("Hardware", snapshot.System.HardwareModel ?? "Unavailable"),
            new("OS", $"{snapshot.System.OperatingSystem.Name ?? "Unavailable"} {snapshot.System.OperatingSystem.Version}".Trim()),
            new("CPU", snapshot.System.Cpu.Model ?? "Unavailable"),
        };

        if (snapshot.Firmware is { } firmware)
        {
            var date = firmware.ReleaseDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            lines.Add(new("Firmware", string.Join(' ', new[] { firmware.Vendor, firmware.Version, date is null ? null : $"({date})" }.OfType<string>())));
        }

        foreach (var module in snapshot.MemoryModules)
        {
            var parts = new[]
            {
                module.MemoryType,
                module.CapacityBytes is { } bytes ? string.Create(CultureInfo.InvariantCulture, $"{bytes / (1024.0 * 1024 * 1024):F0} GiB") : null,
                module.ConfiguredSpeedMts is { } speed ? string.Create(CultureInfo.InvariantCulture, $"{speed} MT/s") : null,
                module.ConfiguredVoltageMillivolts is { } mv ? string.Create(CultureInfo.InvariantCulture, $"{mv} mV as reported") : null,
                module.PartNumber,
            };
            lines.Add(new($"RAM {module.Slot}", string.Join(", ", parts.OfType<string>())));
        }

        foreach (var gpu in snapshot.Gpus)
        {
            var driver = gpu.VendorDriverVersion is null ? gpu.DriverVersion : $"{gpu.VendorDriverVersion} ({gpu.DriverVersion})";
            lines.Add(new("GPU", $"{gpu.Name}, driver {driver ?? "unavailable"}"));
        }

        Replace(Configuration, lines);
    }

    private static FindingItem ToFindingItem(Finding finding, IReadOnlyList<string> dates)
    {
        var note = finding.Resolution?.Note is { } text ? $" ({text})" : string.Empty;
        var status = finding.Resolution is not { } resolution
            ? null
            : finding.State switch
            {
                FindingState.Recurred => $"RECURRED: {finding.CountSinceResolved} time(s) since resolved on {resolution.ResolvedAt:yyyy-MM-dd}{note}",
                FindingState.Ignored => $"Ignored since {resolution.ResolvedAt:yyyy-MM-dd}{note}",
                _ => $"Resolved on {resolution.ResolvedAt:yyyy-MM-dd}{note}",
            };

        return new FindingItem(
            finding.Key,
            finding.ShortId,
            finding.Title.Replace("Microsoft-Windows-", string.Empty, StringComparison.Ordinal),
            string.Create(CultureInfo.InvariantCulture, $"{finding.Count}x"),
            // A comma, not "..": the two dates are separate occurrences, not a continuous period.
            finding.FirstSeen.Date == finding.LastSeen.Date
                ? $"{finding.FirstSeen.LocalDateTime:yyyy-MM-dd}"
                : $"{finding.FirstSeen.LocalDateTime:yyyy-MM-dd}, {finding.LastSeen.LocalDateTime:yyyy-MM-dd}",
            status,
            finding.State,
            dates);
    }

    // Replacing contents (rather than the collection) keeps the bindings attached to the same object.
    private static void Replace<T>(ObservableCollection<T> collection, IEnumerable<T> items)
    {
        collection.Clear();
        foreach (var item in items)
        {
            collection.Add(item);
        }
    }

    private static SolidColorBrush Brush(string hex) => new(Color.Parse(hex));

    private static string Format(DateTimeOffset time) =>
        time.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    private static string ShortProvider(string provider) =>
        provider.StartsWith("Microsoft-Windows-", StringComparison.Ordinal) ? provider["Microsoft-Windows-".Length..] : provider;

    private static string Describe(CrashKind kind) => CrashKindText.Describe(kind);
}
