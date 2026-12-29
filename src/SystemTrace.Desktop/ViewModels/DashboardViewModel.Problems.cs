using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SystemTrace.Core.Analysis;
using SystemTrace.Core.Models;
using SystemTrace.Services;
using SystemTrace.Storage;

namespace SystemTrace.Desktop.ViewModels;

// What connects the dashboard to the Problems tab: the verdict at the top, and marking things as dealt with.
public sealed partial class DashboardViewModel
{
    private const int MaxInstalledBefore = 3;

    private ConfigurationSnapshot? _snapshot;
    private ProblemReview? _review;

    public ProblemsViewModel Problems { get; }

    [ObservableProperty]
    public partial string Verdict { get; set; } = "Reading the system's logs...";

    [ObservableProperty]
    public partial string VerdictDetail { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool HasProblems { get; set; }

    [ObservableProperty]
    public partial bool HasNoProblems { get; set; }

    [ObservableProperty]
    public partial string LastRecordingText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string LastScanText { get; set; } = string.Empty;

    [RelayCommand]
    private void OpenProblems() => SelectedTab = (int)AppTab.Problems;

    [RelayCommand]
    private void BeginRecording()
    {
        SelectedTab = (int)AppTab.Recordings;
        if (Recordings.CanStartRecording)
        {
            Recordings.StartRecordingCommand.Execute(null);
        }
    }

    // Only opens the tab: a scan can ask for administrator permission, so the user starts it where its options are.
    [RelayCommand]
    private void OpenDeepScan() => SelectedTab = (int)AppTab.System;

    private void ShowProblems(EventOverview overview, ProblemReview review)
    {
        var unread = overview.Sources.Where(s => s.Status != EventSourceStatus.Read).Select(s => s.Source).ToList();
        var count = review.Problems.Count;
        var hasHandled = overview.Findings.Any(f => f.State is FindingState.Resolved or FindingState.Ignored && !f.Key.StartsWith("event:", StringComparison.Ordinal));
        Verdict = count switch
        {
            1 => "1 problem to look at",
            > 1 => $"{count} problems to look at",
            _ => hasHandled ? "Nothing left to look at" : "No problems found",
        };
        VerdictDetail = count > 0
            ? $"Most important: {review.Problems[0].Title}."
            : $"No crashes left to look at {WindowDescription(overview)}. {(OffersDeepScan ? "A recording or deep scan" : "A recording")} can find things the logs miss.";
        if (unread.Count > 0)
        {
            VerdictDetail += $" Not every log could be read: {string.Join(", ", unread)}.";
        }

        HasProblems = count > 0;
        HasNoProblems = count == 0;
        LastRecordingText = review.LastRecording is { } recording ? $"Last one: {ProblemBuilder.Day(recording)}" : "Never recorded on this PC";
        LastScanText = review.LastDeepScan is { } scan ? $"Last one: {ProblemBuilder.Day(scan)}" : "Never run on this PC";

        var findings = overview.Findings.ToDictionary(f => f.Key, StringComparer.Ordinal);
        Problems.Show(
            review,
            Verdict,
            count > 1 ? $"{Summary} Most important first." : Summary,
            $"Logs checked {DateTimeOffset.Now.ToString("MMM d, HH:mm", CultureInfo.InvariantCulture)}. Last recording: {When(review.LastRecording)}.{(OffersDeepScan ? $" Last deep scan: {When(review.LastDeepScan)}." : string.Empty)}",
            HasCrashDumps,
            crash => ToCrashRowItem(crash, findings[crash.Key]));
    }

    private static string When(DateTimeOffset? time) => time is { } t ? ProblemBuilder.Day(t) : "never";

    private CrashRowItem ToCrashRowItem(CrashRow crash, Finding finding)
    {
        var installed = crash.InstalledBefore.Count > 0
            ? string.Join(Environment.NewLine, crash.InstalledBefore.Take(MaxInstalledBefore))
                + (crash.InstalledBefore.Count > MaxInstalledBefore ? $"{Environment.NewLine}and {crash.InstalledBefore.Count - MaxInstalledBefore} more" : string.Empty)
            : crash.WeekCovered ? "Nothing logged" : "Not known: the history starts later";
        return new CrashRowItem(
            crash.At,
            crash.At.ToLocalTime().ToString("MMM d, HH:mm", CultureInfo.InvariantCulture),
            crash.What,
            crash.Code ?? "No code recorded",
            installed,
            string.Join(Environment.NewLine, crash.Incident?.Notes ?? []),
            "Evidence: " + string.Join(", ", crash.Incident?.Evidence.Select(e => PlainText.Source(ShortProvider(e.Provider), e.EventId)).Distinct() ?? []),
            CrashKindText.Describe(crash.Incident?.Kind ?? CrashKind.KernelCrash),
            _crashesWithRecording.Contains(crash.At),
            ToFindingItem(finding, []))
        {
            AllInstalledBefore = crash.InstalledBefore.Count > MaxInstalledBefore ? string.Join(Environment.NewLine, crash.InstalledBefore) : null,
        };
    }

    /// <summary>
    /// After the user marked something: applies the new answers to what's already loaded. Reading the logs again takes
    /// seconds and wouldn't tell anything new.
    /// </summary>
    private async Task ReloadAnswersAsync()
    {
        if (_overview is not { } overview)
        {
            return;
        }

        _loadVersion++;
        var snapshot = _snapshot;
        try
        {
            var (updated, review) = await Task.Run(() =>
            {
                using var store = HistoryStore.Open(_historyPath);
                var reviewed = overview with { Findings = FindingReview.Review(overview.Analysis, overview.Events, store.GetResolutions()) };
                return (reviewed, ProblemLoader.Load(store, reviewed, snapshot));
            });
            _overview = updated;
            _review = review;
            ShowOverview(updated);
        }
#pragma warning disable CA1031 // The UI boundary: any failure is shown to the user instead of crashing the app.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Status = $"Saved, but the lists couldn't be updated: {ex.Message}";
        }
    }

    // The problems list, for sending to whoever is helping.
    private sealed class ProblemsExport(DashboardViewModel dashboard) : IExportSource
    {
        public string ExportNoun => "problems";

        public string ExportDescription =>
            "The problems listed here in plain words, with their crashes and this PC's hardware. A small file; the dashboard's report "
            + "also has the original log records.";

        public bool CanExport => dashboard._review is not null;

        public PreparedExport? PrepareExport()
        {
            if (dashboard._review is not { } review)
            {
                return null;
            }

            var (since, until) = dashboard.CurrentWindow();
            return new PreparedExport(
                ProblemExporter.DefaultFileName(DateTimeOffset.Now),
                async (store, path, hide, cancellationToken) =>
                    $"Saved problems to {await ProblemExporter.ExportAsync(store, review, since, until, path, hide, cancellationToken)}.");
        }
    }
}
