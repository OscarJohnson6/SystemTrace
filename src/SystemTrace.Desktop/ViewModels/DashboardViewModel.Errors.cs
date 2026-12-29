using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SystemTrace.Core.Analysis;
using SystemTrace.Core.Models;
using SystemTrace.Services;

namespace SystemTrace.Desktop.ViewModels;

// The side list: the newest errors and the ones that keep coming back.
public sealed partial class DashboardViewModel
{
    private const int RecentErrorsShown = 4;

    private List<ErrorItem> _recentErrors = [];

    public ObservableCollection<ErrorItem> RecentErrors { get; } = [];

    /// <summary>Everything logged more than once, most frequent first.</summary>
    public ObservableCollection<ErrorItem> RepeatedErrors { get; } = [];

    [ObservableProperty]
    public partial bool HasRecentErrors { get; set; }

    [ObservableProperty]
    public partial bool HasRepeatedErrors { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RecentErrorsLabel))]
    public partial bool ShowAllRecentErrors { get; set; }

    public bool HasMoreRecentErrors => _recentErrors.Count > RecentErrorsShown;

    public string RecentErrorsLabel => ShowAllRecentErrors ? "Show fewer" : $"Show {_recentErrors.Count - RecentErrorsShown} more";

    /// <summary>Show Windows' own message instead of the simple name.</summary>
    [ObservableProperty]
    public partial bool ShowExactErrors { get; set; }

    [RelayCommand]
    private void ToggleRecentErrors()
    {
        ShowAllRecentErrors = !ShowAllRecentErrors;
        ShowRecentErrors();
    }

    private void ShowRecentErrors()
    {
        Replace(RecentErrors, ShowAllRecentErrors ? _recentErrors : _recentErrors.Take(RecentErrorsShown));
        OnPropertyChanged(nameof(HasMoreRecentErrors));
        OnPropertyChanged(nameof(RecentErrorsLabel));
    }

    private void ShowErrors(EventOverview overview)
    {
        var findings = overview.Findings.ToDictionary(f => f.Key, StringComparer.Ordinal);
        var items = overview.Events
            .Where(e => EventAnalyzer.RecurringKinds.Contains(e.Kind))
            .GroupBy(FindingReview.KeyFor, StringComparer.Ordinal)
            .Where(g => findings.TryGetValue(g.Key, out var f) && (ShowResolved || f.State is not (FindingState.Resolved or FindingState.Ignored)))
            .Select(g =>
            {
                var times = g.Select(e => e.Timestamp).OrderDescending().ToList();
                var newest = g.MaxBy(e => e.Timestamp)!;
                return (Last: times[0], times.Count, Item: new ErrorItem(
                    PlainText.Event(newest.Kind, newest.EventId, newest.Subject),
                    newest.Message ?? "Windows' message text couldn't be read.",
                    PlainText.Source(ShortProvider(newest.Provider), newest.EventId),
                    times.Count == 1 ? ProblemBuilder.Day(times[0]) : string.Create(CultureInfo.InvariantCulture, $"{ProblemBuilder.Day(times[0])}, {times.Count:N0} times"),
                    $"Last on {ProblemBuilder.Day(times[0])}",
                    string.Create(CultureInfo.InvariantCulture, $"x{times.Count}"),
                    ToFindingItem(findings[g.Key], times)));
            })
            .ToList();

        _recentErrors = items.OrderByDescending(i => i.Last).Select(i => i.Item).ToList();
        HasRecentErrors = _recentErrors.Count > 0;
        ShowRecentErrors();
        Replace(RepeatedErrors, items.Where(i => i.Count > 1).OrderByDescending(i => i.Count).ThenByDescending(i => i.Last).Select(i => i.Item));
        HasRepeatedErrors = RepeatedErrors.Count > 0;
    }
}
