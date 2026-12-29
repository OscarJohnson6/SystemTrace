using System.Collections.ObjectModel;
using System.Globalization;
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
    /// <summary>One error can occur thousands of times; the newest dates are what matters.</summary>
    private const int MaxDates = 100;

    private readonly string _historyPath;

    // Set after construction, so choosing the initial window doesn't start a refresh by itself.
    private readonly bool _initialized;

    // The last loaded data, so toggling "Show resolved" re-renders without re-reading the logs.
    private EventOverview? _overview;

    // Crashes (by detection time) with a live recording that ended in the hour before them.
    private HashSet<DateTimeOffset> _crashesWithRecording = [];

    /// <summary>The Recordings tab.</summary>
    public RecordingsViewModel Recordings { get; }

    /// <summary>The System tab: deep scans and the inventory they saved.</summary>
    public SystemViewModel SystemTab { get; }

    /// <summary>The TabControl's index; see <see cref="AppTab"/>. Bound so commands can switch tabs, and saved so the app reopens on it.</summary>
    [ObservableProperty]
    public partial int SelectedTab { get; set; }

    [RelayCommand]
    private async Task ShowCrashRecordingAsync(CrashRowItem crash)
    {
        SelectedTab = (int)AppTab.Recordings;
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
        _reportExport = new ReportExport(this);
        _problemsExport = new ProblemsExport(this);
        Problems = new ProblemsViewModel(TryWriteAsync, ReloadAnswersAsync);
        Recordings = new RecordingsViewModel(historyPath);
        SystemTab = new SystemViewModel(historyPath);
        WatchExportability(Recordings);
        WatchExportability(SystemTab);
        SystemTab.ScanCompleted += (_, _) => _ = RefreshCommand.ExecuteAsync(null);
        SelectedTab = (int)ReadSavedTab(historyPath);
        SelectedAge = AgeOptions[0];
        LoadSettings();
        DumpProgress.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(ProgressTracker.IsActive)) { OnPropertyChanged(nameof(ShowBusyBar)); } };
        SelectedWindow = WindowOptions[1];
        ResetNoteForm();

        _initialized = true;
    }

    /// <summary>Called when the app closes: stops a live recording and saves what's buffered.</summary>
    public void Dispose()
    {
        StopWatching();
        Recordings.Dispose();
    }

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
    /// <summary>What this system can't do isn't offered.</summary>
    public bool OffersDeepScan { get; } = DeepScan.IsSupported;

    public bool OffersDumpAnalysis { get; } = PlatformServices.Current.CrashDumps is not null;

    public bool HasDumpsOrTests => HasCrashDumps || HasHardwareTests;

    /// <summary>Closed unless the user opens it: most people never need the files. Remembered in the history database's settings.</summary>
    [ObservableProperty]
    public partial bool DumpsExpanded { get; set; }

    private const string DumpsExpandedSetting = "ui.dumps_card_expanded";

    // Called by the generated DumpsExpanded setter: the section opens and closes by itself, this only remembers it.
    partial void OnDumpsExpandedChanged(bool value)
    {
        if (_dumpsExpandedLoaded)
        {
            _ = TryWriteAsync(store => store.SetSetting(DumpsExpandedSetting, value ? "1" : "0"));
        }
    }

    private bool _dumpsExpandedLoaded;

    // The dump files found by the last refresh; matched to crashes whenever the overview is shown.
    private IReadOnlyList<DumpFile> _dumpFiles = [];

    [ObservableProperty]
    public partial bool ShowResolved { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowBusyBar), nameof(CanExportCurrent))]
    public partial bool IsBusy { get; set; }

    /// <summary>The footer's busy bar, except while a card shows its own, measurable progress.</summary>
    public bool ShowBusyBar => IsBusy && !DumpProgress.IsActive && !SystemTab.Scan.IsActive;

    [ObservableProperty]
    public partial string Status { get; set; } = "Starting...";

    [ObservableProperty]
    public partial string Summary { get; set; } = string.Empty;

    public ObservableCollection<ConfigurationLine> Configuration { get; } = [];

    public ObservableCollection<NoteItem> Notes { get; } = [];

    // ---- Resolve dialog ----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsResolveOpen))]
    public partial ResolveSubject? ResolveTarget { get; set; }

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
        _loadVersion++;
        Status = "Reading system logs and hardware configuration...";
        try
        {
            var (since, until) = CurrentWindow();

            // All of this blocks (event log, WMI, SQLite), so it runs on a background thread. After the
            // await, execution continues on the UI thread, where it is safe to update bound properties.
            var (overview, snapshot, notes, recorded, dumpsExpanded, review, hasDebugger, notSaved) = await Task.Run(
                async () =>
                {
                    StorageNotice ??= PlatformServices.Current.StorageRedirectionNotice(_historyPath) ?? string.Empty;
                    using var store = HistoryStore.OpenToUpdate(_historyPath);
                    var overview = await EventOverviewLoader.LoadAsync(store, since, until, cancellationToken);
                    var snapshot = await PlatformServices.Current.Configuration.GetSnapshotAsync(cancellationToken);
                    store.SaveSnapshotIfChanged(snapshot);
                    _dumpFiles = PlatformServices.Current.CrashDumps?.List() ?? [];
                    _dumpAnalyses = store.GetDumpAnalyses().ToDictionary(a => a.FileName, StringComparer.OrdinalIgnoreCase);
                    return (overview, snapshot, store.GetNotes(), CrashesWithRecording(store, overview), store.GetSetting(DumpsExpandedSetting) == "1",
                        overview is null ? null : ProblemLoader.Load(store, overview, snapshot),
                        DumpAnalysisService.HasDebugger(_historyPath),
                        store.NotSavedNotice);
                },
                cancellationToken);

            NotSavedNotice = notSaved;
            _crashesWithRecording = recorded;
            if (!_dumpsExpandedLoaded)
            {
                DumpsExpanded = dumpsExpanded;
                _dumpsExpandedLoaded = true;
            }

            ApplyCrashFilesDefault(hasDebugger);
            ShowConfiguration(snapshot);
            await Recordings.LoadSessionsAsync();
            await SystemTab.LoadScansAsync();
            Replace(Notes, notes.OrderByDescending(n => n.At).Select(n => new NoteItem($"#{n.Id}", Format(n.At), n.Text)));
            _overview = overview;
            _unshownEvents = false;
            _snapshot = snapshot;
            _review = review;
            OnPropertyChanged(nameof(CanExportCurrent));
            if (overview is null)
            {
                Verdict = "Problems can't be found on this platform yet";
                Summary = "Event collection is not implemented on this platform yet.";
                Status = "Configuration only.";
                return;
            }

            ShowOverview(overview);
            Status = $"Updated {Format(DateTimeOffset.Now)}. History: {DisplayPath.Shorten(_historyPath)}";
        }
#pragma warning disable CA1031 // The UI boundary: any failure is shown to the user instead of crashing the app.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Status = $"Refresh failed: {ProgramFile.Describe(ex)}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    // ---- Resolving ----

    [RelayCommand]
    private void BeginResolve(FindingItem item) => OpenResolveDialog(new ResolveSubject(item.Key, item.Title), null);

    /// <summary>Change the date, the note or the kind of something already marked.</summary>
    [RelayCommand]
    private void EditSettled(SettledRow row) => OpenResolveDialog(new ResolveSubject(row.Key, row.Title), row.Resolution);

    private void OpenResolveDialog(ResolveSubject subject, FindingResolution? existing)
    {
        ResolveTarget = subject;
        ResolveAsIgnore = existing?.Kind == ResolutionKind.Ignored;
        ResolveWhen = existing is null ? NowText() : Format(existing.ResolvedAt);
        ResolveNote = existing?.Note ?? string.Empty;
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
        await ReloadAnswersAsync();

        if (resolution.Kind == ResolutionKind.Ignored)
        {
            Status = $"Ignoring \"{target.Title}\". It's still collected and charted, but hidden and never flagged. \"Show resolved and ignored\" lists it again.";
            return;
        }

        // Say immediately whether it has already happened again since the chosen date.
        var updated = _overview?.Findings.FirstOrDefault(f => f.Key == target.Key);
        Status = updated?.State == FindingState.Recurred
            ? $"Resolved \"{target.Title}\", but it has occurred {updated.CountSinceResolved} time(s) since {Format(at)}, so it is listed again."
            : $"Resolved \"{target.Title}\" as of {Format(at)}. Older occurrences are hidden; if it happens again it comes back.";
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
            await ReloadAnswersAsync();
            Status = $"\"{item.Title}\" is active again.";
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
            Status = $"Could not save: {ProgramFile.Describe(ex)}";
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

        var dumps = DumpMatching.Match(crashes, _dumpFiles, overview.Since, overview.Until);
        Replace(CrashDumps, dumps.Select(ToDumpItem));
        HasCrashDumps = CrashDumps.Count > 0;
        ShowDumpsPending(dumps);

        ShowTimeline(overview);
        ShowInstalls(overview);
        ShowErrors(overview);
        if (_review is not null)
        {
            ShowProblems(overview, _review);
        }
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

    private static FindingItem ToFindingItem(Finding finding, List<DateTimeOffset> times)
    {
        var note = finding.Resolution?.Note is { } text ? $" ({text})" : string.Empty;
        var status = finding.Resolution is not { } resolution
            ? null
            : finding.State switch
            {
                FindingState.Recurred => $"Happened {finding.CountSinceResolved} time(s) since resolved on {resolution.ResolvedAt:yyyy-MM-dd}{note}",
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
            times.Take(MaxDates).Select(Format).ToList(),
            times.Count);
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

    private static string Format(DateTimeOffset time) =>
        time.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    private static string ShortProvider(string provider) =>
        provider.StartsWith("Microsoft-Windows-", StringComparison.Ordinal) ? provider["Microsoft-Windows-".Length..] : provider;
}
