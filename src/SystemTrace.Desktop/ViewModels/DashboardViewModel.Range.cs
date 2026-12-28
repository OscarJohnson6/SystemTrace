using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SystemTrace.Core.Analysis;
using SystemTrace.Services;

namespace SystemTrace.Desktop.ViewModels;

// The dashboard's time window: the preset ranges and the custom start/end range.
// "partial" means this is the same class as DashboardViewModel.cs, split across files by topic.
public sealed partial class DashboardViewModel
{
    // The custom range's applied dates. Null until Apply is pressed the first time.
    private DateTimeOffset? _customStart;
    private DateTimeOffset? _customEnd;

    public bool IsCustomRange => SelectedWindow.IsCustom;

    public bool IsPresetRange => !SelectedWindow.IsCustom;

    /// <summary>Start date for a custom range. Picked from a pop-up calendar; the header doesn't scroll, so the mouse wheel can't change it by accident.</summary>
    [ObservableProperty]
    public partial DateTime? CustomStart { get; set; } = DateTime.Today.AddDays(-30);

    [ObservableProperty]
    public partial DateTime? CustomEnd { get; set; } = DateTime.Today;

    [ObservableProperty]
    public partial string? RangeError { get; set; }

    [RelayCommand]
    private async Task ApplyCustomRangeAsync()
    {
        if (CustomStart is not { } start || CustomEnd is not { } end)
        {
            RangeError = "Pick a start and an end date.";
            return;
        }

        if (end < start)
        {
            RangeError = "The end date is before the start date.";
            return;
        }

        RangeError = null;

        // Whole days: from the start date's midnight to the end of the end date.
        _customStart = LocalMidnight(start);
        _customEnd = LocalMidnight(end).AddDays(1).AddTicks(-1);
        await RefreshCommand.ExecuteAsync(null);
    }

    /// <summary>Back from the custom range to the preset list.</summary>
    [RelayCommand]
    private void UsePresetRanges() => SelectedWindow = WindowOptions[1];

    /// <summary>The (since, until) window the refresh loads. Null since means all history; null until means now.</summary>
    private (DateTimeOffset? Since, DateTimeOffset? Until) CurrentWindow()
    {
        if (SelectedWindow.IsCustom)
        {
            return (_customStart, _customEnd);
        }

        SinceParser.TryParse(SelectedWindow.Since, DateTimeOffset.Now, out var since);
        return (since, null);
    }

    private string WindowDescription(EventOverview overview) =>
        SelectedWindow.IsCustom && overview.Since is { } since
            ? $"from {since.LocalDateTime:yyyy-MM-dd} to {(overview.Until ?? DateTimeOffset.Now).LocalDateTime:yyyy-MM-dd}"
            : SelectedWindow.Since == "all" ? "in all saved history" : $"in the {SelectedWindow.Label.ToLowerInvariant()}";

    private static DateTimeOffset LocalMidnight(DateTime date)
    {
        var midnight = date.Date;
        return new DateTimeOffset(midnight, TimeZoneInfo.Local.GetUtcOffset(midnight));
    }
}
