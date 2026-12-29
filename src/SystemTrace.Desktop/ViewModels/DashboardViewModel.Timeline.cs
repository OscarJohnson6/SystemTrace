using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SystemTrace.Core.Analysis;
using SystemTrace.Core.Models;
using SystemTrace.Desktop.Controls;
using SystemTrace.Services;

namespace SystemTrace.Desktop.ViewModels;

// The graph: crashes, errors and installs on one time axis. Clicking a day lists exactly what happened then.
public sealed partial class DashboardViewModel
{
    [ObservableProperty]
    public partial IReadOnlyList<TimelineColumn> TimelineColumns { get; set; } = [];

    /// <summary>Drawn over the columns from before Windows' crash records begin, so an empty row there doesn't look like good news.</summary>
    [ObservableProperty]
    public partial string? TimelineCrashNote { get; set; }

    private const string NoCrashRecords = ". Crashes then aren't known: the system had already overwritten its records";

    private const string GapReason = "no records. The system overwrote its logs before SystemTrace was opened again, so nothing is known about this time";

    [ObservableProperty]
    public partial string TimelineTitle { get; set; } = "What happened";

    [ObservableProperty]
    public partial int SelectedColumn { get; set; } = -1;

    public ObservableCollection<BarDetailRow> DayDetails { get; } = [];

    [ObservableProperty]
    public partial string? DayHeading { get; set; }

    [ObservableProperty]
    public partial bool HasDayDetails { get; set; }

    [ObservableProperty]
    public partial string TimelineHint { get; set; } = string.Empty;

    private void ShowTimeline(EventOverview overview)
    {
        var now = overview.Until ?? DateTimeOffset.Now;
        var from = overview.Since ?? (overview.Events.Count > 0 ? overview.Events.Min(e => e.Timestamp) : now);
        var granularity = Timeline.ChooseGranularity(now - from);

        const string Crash = "crash", Error = "error", Installed = "installed";
        var buckets = Timeline.FoldGaps(Timeline.Build(
            overview.Analysis.Crashes.Select(c => (c.DetectedAt, Crash))
                .Concat(overview.Events.Where(e => EventAnalyzer.RecurringKinds.Contains(e.Kind)).Select(e => (e.Timestamp, Error)))
                .Concat(overview.Changes.Where(c => !c.Minor && IsFirstAppearance(c, overview)).Select(c => (c.FirstSeen, Installed))),
            from,
            now,
            granularity), overview.Coverage);
        var crashLog = overview.Coverage.Where(c => c.Channel == LogCoverage.CrashLog).ToList();

        SelectedColumn = -1;
        TimelineColumns = buckets.Select((b, i) =>
        {
            if (b.NoRecords)
            {
                return new TimelineColumn(b.Start, b.End, "gap", null, 0, 0, 0, CrashesUnknown: true, $"{GapRange(b.Start, b.End)}: {GapReason}") { NoRecords = true };
            }

            var previous = i == 0 ? (DateTimeOffset?)null : buckets[i - 1].Start;
            var (label, group) = granularity == TimelineGranularity.Month
                ? (b.Start.ToString("MMM", CultureInfo.InvariantCulture), previous?.Year == b.Start.Year ? null : b.Start.ToString("yyyy", CultureInfo.InvariantCulture))
                : (b.Start.Day.ToString(CultureInfo.InvariantCulture), previous?.Month == b.Start.Month ? null : b.Start.ToString("MMM", CultureInfo.InvariantCulture));
            var (crashes, errors, installed) = (b.Counts.GetValueOrDefault(Crash), b.Counts.GetValueOrDefault(Error), b.Counts.GetValueOrDefault(Installed));
            var unknown = crashes == 0 && crashLog.Count > 0 && !crashLog.Any(c => c.Overlaps(b.Start, b.End));
            return new TimelineColumn(
                b.Start, b.End, label, group, crashes, errors, installed, unknown, $"{Range(b.Start, b.End)}: {CountText(crashes, errors, installed)}{(unknown ? NoCrashRecords : string.Empty)}");
        }).ToList();
        TimelineCrashNote = crashLog.Count > 0 && crashLog.Min(c => c.From) is var recordsStart ? $"No crash records before {recordsStart.ToLocalTime().ToString("MMM d, yyyy", CultureInfo.InvariantCulture)}" : null;
        TimelineTitle = $"What happened {WindowDescription(overview)}";
        TimelineHint = granularity switch
        {
            TimelineGranularity.Week => "Each column is a week. Click one to see what happened.",
            TimelineGranularity.Month => "Each column is a month. Click one to see what happened.",
            _ => "Click a day to see what happened.",
        };
    }

    private static string CountText(int crashes, int errors, int installed)
    {
        var parts = new List<string>();
        void Add(int count, string one, string many)
        {
            if (count > 0)
            {
                parts.Add(string.Create(CultureInfo.InvariantCulture, $"{count:N0} {(count == 1 ? one : many)}"));
            }
        }

        Add(crashes, "crash", "crashes");
        Add(errors, "error", "errors");
        Add(installed, "thing installed", "things installed");
        return parts.Count == 0 ? "nothing new" : string.Join(", ", parts);
    }

    // With the year: a gap can span several.
    private static string GapRange(DateTimeOffset start, DateTimeOffset end) =>
        string.Create(CultureInfo.InvariantCulture, $"{start:MMM d, yyyy} to {end.AddHours(-12):MMM d, yyyy}");

    private static string Range(DateTimeOffset start, DateTimeOffset end) =>
        (end - start).TotalDays < 1.5
            ? start.ToString("dddd, MMM d", CultureInfo.InvariantCulture)
            : $"{ProblemBuilder.Day(start)} to {ProblemBuilder.Day(end.AddHours(-12))}";

    // Called by the generated SelectedColumn setter, whether the graph or a date in the table was clicked.
    partial void OnSelectedColumnChanged(int value)
    {
        MarkSelectedInstalls();
        DayDetails.Clear();
        HasDayDetails = _overview is not null && value >= 0 && value < TimelineColumns.Count;
        if (!HasDayDetails)
        {
            return;
        }

        var column = TimelineColumns[value];
        if (column.NoRecords)
        {
            DayHeading = $"{GapRange(column.Start, column.End)}: {GapReason}.";
            return;
        }

        DayHeading = $"{Range(column.Start, column.End)}: {CountText(column.Crashes, column.Errors, column.Installed)}{(column.CrashesUnknown ? NoCrashRecords : string.Empty)}";
        Replace(DayDetails, DayRows(_overview!, column));
    }

    [RelayCommand]
    private void CloseDayDetails() => SelectedColumn = -1;

    // Crashes first, then what was installed, since that's what a crash day is often about, then the errors.
    private static IEnumerable<BarDetailRow> DayRows(EventOverview overview, TimelineColumn column)
    {
        bool Within(DateTimeOffset t) => t >= column.Start && t < column.End;

        var crashes = overview.Analysis.Crashes
            .Where(c => Within(c.DetectedAt))
            .OrderBy(c => c.DetectedAt)
            .Select(c => new BarDetailRow(
                "Crash",
                PlainText.Crash(c) + (c.BugCheck is { } b ? $" ({b.Signature} {b.Name})" : string.Empty),
                string.Join(", ", c.Evidence.Select(e => PlainText.Source(ShortProvider(e.Provider), e.EventId)).Distinct()),
                Time(c.DetectedAt)));

        var installs = overview.Changes
            .Where(c => !c.Minor && c.TimesInPeriod.Any(Within))
            .Select(c => new BarDetailRow(
                IsFirstAppearance(c, overview) && Within(c.FirstSeen) ? "Installed" : "Again",
                $"{ChangeTimeline.Describe(c.Type)}: {ChangeName(c)}",
                string.Empty,
                Time(c.TimesInPeriod.First(Within))));

        var errors = EventBreakdown.Build(overview.Events, column.Start, column.End, EventAnalyzer.RecurringKinds)
            .Select(r => new BarDetailRow(
                string.Create(CultureInfo.InvariantCulture, $"{r.Count:N0}x"),
                PlainText.Event(r.Kind, r.EventId, r.Subject),
                PlainText.Source(ShortProvider(r.Provider), r.EventId),
                r.Count == 1 ? Time(r.First) : $"{Time(r.First)} to {Time(r.Last)}"));

        return crashes.Concat(installs).Concat(errors);
    }

    private static string Time(DateTimeOffset time) =>
        time.ToLocalTime().ToString("MMM d HH:mm", CultureInfo.InvariantCulture);
}
