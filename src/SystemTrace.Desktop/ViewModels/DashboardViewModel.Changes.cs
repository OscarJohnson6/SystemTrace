using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using SystemTrace.Core.Analysis;
using SystemTrace.Core.Models;
using SystemTrace.Services;

namespace SystemTrace.Desktop.ViewModels;

// Changes: updates, drivers, services and programs Windows logged as installed or removed, as a list and as
// markers on the crash chart, so "crashes started right after X was installed" is visible at a glance.
public sealed partial class DashboardViewModel
{
    /// <summary>Installer runs, newest first.</summary>
    public ObservableCollection<ChangeItem> Changes { get; } = [];

    [ObservableProperty]
    public partial bool HasChanges { get; set; }

    /// <summary>Include Defender definition updates and Store app updates, which are hidden by default.</summary>
    [ObservableProperty]
    public partial bool ShowRoutineChanges { get; set; }

    [ObservableProperty]
    public partial string ChangesSummary { get; set; } = string.Empty;

    partial void OnShowRoutineChangesChanged(bool value)
    {
        if (_overview is not null)
        {
            ShowChanges(_overview);
        }
    }

    private void ShowChanges(EventOverview overview)
    {
        var all = overview.Changes;
        var shown = all.Where(c => ShowRoutineChanges || !c.Minor).ToList();
        var bursts = ChangeTimeline.Bursts(shown);

        Replace(Changes, bursts.Select(b =>
        {
            var change = b.Newest;
            var details = new List<string>();
            if (change.TotalCount > 1 || !change.IsNewInPeriod(overview.Since))
            {
                details.Add(change.AtLogStart
                    ? $"{change.TotalCount} times, first logged {Format(change.FirstSeen)} (as far back as the logs go)"
                    : $"{change.TotalCount} times, first {Format(change.FirstSeen)}");
            }

            if (change.Path is not null)
            {
                details.Add(change.Path);
            }

            return new ChangeItem(
                Format(b.Time),
                ChangeTimeline.Describe(change.Type),
                ChangeName(change),
                details.Count == 0 ? null : string.Join(Environment.NewLine, details),
                b.Changes.Skip(1).Select(ChangeName).ToList(),
                change.Type is ChangeType.DriverInstalled or ChangeType.DriverUpdate);
        }));
        HasChanges = Changes.Count > 0;

        var hidden = all.Count - shown.Count;
        ChangesSummary = (Changes.Count == 0 ? "Nothing was installed or removed in this period." : string.Empty)
            + (hidden > 0 && !ShowRoutineChanges
                ? string.Create(CultureInfo.InvariantCulture, $" {hidden} routine update(s) hidden.").TrimStart()
                : string.Empty);
    }

    /// <summary>
    /// The changes worth marking on the crash chart, by time: real first appearances only, so a driver that
    /// re-registers every time its program starts isn't marked a hundred times.
    /// </summary>
    private static List<(DateTimeOffset Time, string Text)> ChartChanges(EventOverview overview) =>
        overview.Changes
            .Where(c => !c.Minor && c.IsNewInPeriod(overview.Since) && !c.AtLogStart)
            .Select(c => (c.FirstSeen, $"{ChangeTimeline.Describe(c.Type)}: {ChangeName(c)}"))
            .ToList();

    private static string ChangeName(ChangeGroup change) =>
        change.Version is null || change.Name.Contains(change.Version, StringComparison.Ordinal)
            ? change.Name
            : $"{change.Name} {change.Version}";
}
