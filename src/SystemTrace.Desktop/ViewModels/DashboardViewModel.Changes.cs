using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SystemTrace.Core.Analysis;
using SystemTrace.Core.Models;
using SystemTrace.Services;

namespace SystemTrace.Desktop.ViewModels;

// "Installed and updated": the table under the graph, with what each thing is and whether it replaced something.
public sealed partial class DashboardViewModel
{
    private const int InstallsPerPage = 25;

    private List<InstallRow> _installs = [];
    private int _installsShown = InstallsPerPage;
    private bool _sortByName;
    private bool _sortDescending = true;

    /// <summary>The rows shown: filtered, sorted, and only the first page until more are asked for.</summary>
    public ObservableCollection<InstallRow> Installs { get; } = [];

    public IReadOnlyList<InstallFilter> InstallFilters { get; } = new List<InstallFilter>
    {
        new("All", null) { IsSelected = true },
        new("Windows updates", [ChangeType.WindowsUpdate]),
        new("Drivers", [ChangeType.DriverUpdate, ChangeType.DriverInstalled]),
        new("Programs", [ChangeType.ProgramInstalled, ChangeType.ProgramRemoved]),
        new("Services", [ChangeType.ServiceInstalled]),
    }.Where(f => f.Types is null || f.Types.Intersect(PlatformServices.Current.LoggedChanges).Any()).ToList();

    /// <summary>Under the list: what the logs leave out, and how to read it.</summary>
    public string InstallsHint { get; } = string.Join(' ', new[]
    {
        PlatformServices.Current.LoggedChangesNote,
        DeepScan.IsSupported ? "A deep scan lists everything." : null,
        "Something installed shortly before a crash is a clue, not proof.",
    }.Where(t => t is not null));

    /// <summary>Include Defender definition updates and Store app updates, which are hidden by default.</summary>
    [ObservableProperty]
    public partial bool ShowRoutineChanges { get; set; }

    [ObservableProperty]
    public partial string InstallsNote { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMoreInstalls))]
    public partial string? MoreInstallsLabel { get; set; }

    public bool HasMoreInstalls => MoreInstallsLabel is not null;

    public string DateHeader => "Date" + (_sortByName ? string.Empty : _sortDescending ? " ▼" : " ▲");

    public string NameHeader => "Name" + (!_sortByName ? string.Empty : _sortDescending ? " ▼" : " ▲");

    partial void OnShowRoutineChangesChanged(bool value)
    {
        if (_overview is not null)
        {
            ShowInstalls(_overview);
        }
    }

    [RelayCommand]
    private void FilterInstalls(InstallFilter filter)
    {
        foreach (var f in InstallFilters)
        {
            f.IsSelected = f == filter;
        }

        if (_overview is not null)
        {
            ShowInstalls(_overview);
        }
    }

    [RelayCommand]
    private void SortInstallsByDate() => SortInstalls(byName: false);

    [RelayCommand]
    private void SortInstallsByName() => SortInstalls(byName: true);

    // The first click sorts the usual way round (newest first, A to Z), the next one reverses it.
    private void SortInstalls(bool byName)
    {
        _sortDescending = byName == _sortByName ? !_sortDescending : !byName;
        _sortByName = byName;
        OnPropertyChanged(nameof(DateHeader));
        OnPropertyChanged(nameof(NameHeader));
        ShowInstallPage();
    }

    [RelayCommand]
    private void ShowMoreInstalls()
    {
        _installsShown += 100;
        ShowInstallPage();
    }

    /// <summary>Clicking a row's date shows everything else that happened then.</summary>
    [RelayCommand]
    private void SelectInstallDay(InstallRow row)
    {
        for (var i = 0; i < TimelineColumns.Count; i++)
        {
            if (row.At >= TimelineColumns[i].Start && row.At < TimelineColumns[i].End)
            {
                SelectedColumn = i;
                return;
            }
        }
    }

    private void ShowInstalls(EventOverview overview)
    {
        var types = InstallFilters.First(f => f.IsSelected).Types;
        var wanted = overview.Changes.Where(c => types is null || types.Contains(c.Type)).ToList();
        var shown = wanted.Where(c => ShowRoutineChanges || !c.Minor).ToList();

        _installs = ChangeTimeline.Bursts(shown).Select(b => ToInstallRow(b, overview)).ToList();
        _installsShown = InstallsPerPage;
        ShowInstallPage();

        var hidden = wanted.Count - shown.Count;
        InstallsNote = (_installs.Count == 0 ? "Nothing was logged as installed in this period." : string.Empty)
            + (hidden > 0 ? string.Create(CultureInfo.InvariantCulture, $" {hidden} routine update(s) hidden.") : string.Empty);
    }

    private void ShowInstallPage()
    {
        IEnumerable<InstallRow> sorted = (_sortByName, _sortDescending) switch
        {
            (true, true) => _installs.OrderByDescending(r => r.Name, StringComparer.OrdinalIgnoreCase),
            (true, false) => _installs.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase),
            (false, true) => _installs.OrderByDescending(r => r.At),
            _ => _installs.OrderBy(r => r.At),
        };
        Replace(Installs, sorted.Take(_installsShown));
        var left = _installs.Count - Installs.Count;
        MoreInstallsLabel = left > 0 ? $"Show {Math.Min(left, 100)} more" : null;
        MarkSelectedInstalls();
    }

    private void MarkSelectedInstalls()
    {
        var column = SelectedColumn >= 0 && SelectedColumn < TimelineColumns.Count ? TimelineColumns[SelectedColumn] : null;
        foreach (var row in _installs)
        {
            row.IsMarked = column is not null && row.At >= column.Start && row.At < column.End;
        }
    }

    private static InstallRow ToInstallRow(ChangeBurst burst, EventOverview overview)
    {
        var change = burst.Newest;
        var isNew = IsFirstAppearance(change, overview);

        // Something new belongs on the day it appeared; something that was already here, on the day it was last logged.
        var at = isNew ? change.FirstSeen : burst.Time;
        var earlier = change switch
        {
            { Type: ChangeType.ProgramRemoved } => "Removed from this PC",
            { EarlierVersion: { } old } => $"Replaced {old}",
            _ when isNew => "First time seen",
            _ => $"First seen {(change.AtLogStart ? "before " : string.Empty)}{ProblemBuilder.Day(change.FirstSeen)}",
        };

        var details = new List<string> { change.Name };
        if (change.TotalCount > 1)
        {
            details.Add($"Logged {change.TotalCount} times since {Format(change.FirstSeen)}"
                + (change.AtLogStart ? " (as far back as the logs go)" : string.Empty));
        }

        if (change.Path is not null)
        {
            details.Add(change.Path);
        }

        return new InstallRow(
            at,
            Format(at),
            change.Name,
            isNew ? LeadText(change.FirstSeen, overview) : null,
            ChangeTimeline.Describe(change.Type),
            change.Version,
            earlier,
            PlainText.Change(change.Type, change.Name),
            string.Join(Environment.NewLine, details),
            burst.Changes.Skip(1).Select(ChangeName).ToList());
    }

    /// <summary>"2 days before a crash", or null. Close in time is a lead, not proof, so it only states the timing.</summary>
    private static string? LeadText(DateTimeOffset installed, EventOverview overview)
    {
        var next = overview.Analysis.Crashes
            .Select(c => c.DetectedAt)
            .Where(t => t >= installed && t - installed <= ProblemBuilder.LeadTime)
            .Order()
            .Cast<DateTimeOffset?>()
            .FirstOrDefault();
        return next is not { } crash
            ? null
            : (crash.ToLocalTime().Date - installed.ToLocalTime().Date).Days switch
            {
                0 => "Same day as a crash",
                1 => "1 day before a crash",
                var days => $"{days} days before a crash",
            };
    }

    // Real first appearances only: a driver that registers itself every time its program starts isn't new each time.
    private static bool IsFirstAppearance(ChangeGroup change, EventOverview overview) =>
        change.IsNewInPeriod(overview.Since) && !change.AtLogStart && change.Type != ChangeType.ProgramRemoved;

    private static string ChangeName(ChangeGroup change) =>
        change.Version is null || change.Name.Contains(change.Version, StringComparison.Ordinal)
            ? change.Name
            : $"{change.Name} {change.Version}";
}
