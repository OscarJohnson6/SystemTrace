using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SystemTrace.Core.Analysis;
using SystemTrace.Core.Models;
using SystemTrace.Services;

namespace SystemTrace.Desktop.ViewModels;

// Clicking a chart bar lists exactly what it counts: hovering says "Hardware error: 1892", clicking says which
// device, which event, and whether they were all the same.
public sealed partial class DashboardViewModel
{
    public ObservableCollection<BarDetailRow> BarDetails { get; } = [];

    [ObservableProperty]
    public partial string? BarDetailsHeading { get; set; }

    [ObservableProperty]
    public partial bool HasBarDetails { get; set; }

    [RelayCommand]
    private void ShowBarDetails(ChartBar bar)
    {
        if (_overview is not { } overview)
        {
            return;
        }

        var rows = bar.IsIncidentChart ? IncidentRows(overview, bar) : EventRows(overview, bar);
        Replace(BarDetails, rows);
        HasBarDetails = true;
        var total = bar.IsIncidentChart
            ? overview.Analysis.Crashes.Count(c => c.DetectedAt >= bar.Start && c.DetectedAt < bar.End)
            : rows.Sum(r => int.TryParse(r.Count, NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var n) ? n : 0);
        BarDetailsHeading = bar.IsIncidentChart
            ? $"{bar.Range}: {total} crash(es) and unexpected shutdown(s)"
            : string.Create(CultureInfo.InvariantCulture, $"{bar.Range}: {total:N0} recorded error(s), {rows.Count} distinct");
    }

    [RelayCommand]
    private void CloseBarDetails()
    {
        HasBarDetails = false;
        BarDetails.Clear();
    }

    private static List<BarDetailRow> EventRows(EventOverview overview, ChartBar bar) =>
        EventBreakdown.Build(overview.Events, bar.Start, bar.End, EventAnalyzer.RecurringKinds)
            .Select(r => new BarDetailRow(
                r.Count.ToString("N0", CultureInfo.InvariantCulture),
                EventKindText.Describe(r.Kind) + (r.Subject is null ? string.Empty : $": {r.Subject}"),
                $"{ShortProvider(r.Provider)} {r.EventId}",
                r.Count == 1 ? Time(r.First) : $"{Time(r.First)} to {Time(r.Last)}"))
            .ToList();

    // Crashes first, then anything installed in the same period, since that's what a crash bar is often about.
    private static List<BarDetailRow> IncidentRows(EventOverview overview, ChartBar bar)
    {
        var crashes = overview.Analysis.Crashes
            .Where(c => c.DetectedAt >= bar.Start && c.DetectedAt < bar.End)
            .OrderBy(c => c.DetectedAt)
            .Select(c => new BarDetailRow(
                "1",
                CrashKindText.Describe(c.Kind) + (c.BugCheck is { } b ? $": {b.Signature} {b.Name}" : string.Empty),
                string.Join(", ", c.Evidence.Select(e => $"{ShortProvider(e.Provider)} {e.EventId}").Distinct()),
                Time(c.DetectedAt)));

        var changes = overview.Changes
            .Where(c => !c.Minor && c.TimesInPeriod.Any(t => t >= bar.Start && t < bar.End))
            .Select(c => new BarDetailRow(
                string.Empty,
                $"{ChangeTimeline.Describe(c.Type)}: {ChangeName(c)}",
                "Changes",
                Time(c.TimesInPeriod.First(t => t >= bar.Start && t < bar.End))));

        return crashes.Concat(changes).ToList();
    }

    private static string Time(DateTimeOffset time) =>
        time.ToLocalTime().ToString("MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
}
