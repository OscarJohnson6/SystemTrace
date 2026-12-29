using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SystemTrace.Core.Analysis;
using SystemTrace.Core.Models;
using SystemTrace.Services;
using SystemTrace.Storage;

namespace SystemTrace.Desktop.ViewModels;

/// <summary>One problem as a card that opens and closes.</summary>
public sealed partial class ProblemItem(Problem problem, IReadOnlyList<CrashRowItem> crashes, bool hasCrashFiles) : ObservableObject
{
    public Problem Problem { get; } = problem;

    public IReadOnlyList<CrashRowItem> Crashes { get; } = crashes;

    [ObservableProperty]
    public partial bool IsExpanded { get; set; }

    public string UrgencyText => Problem.Urgency switch
    {
        ProblemUrgency.LookFirst => "Look at this first",
        ProblemUrgency.WorthChecking => "Worth checking",
        _ => "When you have time",
    };

    public bool IsUrgent => Problem.Urgency == ProblemUrgency.LookFirst;

    public bool HasCameBack => Problem.CameBack is not null;

    public bool HasCrashes => Crashes.Count > 0;

    /// <summary>Only a crash Windows recorded a stop code for leaves a file that can be read.</summary>
    public bool OffersCrashFiles => hasCrashFiles && Problem.Id == "crashes:kernel";

    public string FoundIn => $"Found in: {Problem.FoundIn}";
}

/// <param name="Finding">This kind of crash, so it can be marked on its own when a problem covers several kinds.</param>
public sealed record CrashRowItem(
    DateTimeOffset DetectedAt, string When, string What, string Code, string InstalledBefore, string Notes, string Evidence, string Kind, bool HasRecording, FindingItem Finding)
{
    /// <summary>The whole list, for the details, when the table shows only the newest few.</summary>
    public string? AllInstalledBefore { get; init; }

    public bool HasMoreInstalled => AllInstalledBefore is not null;
}

public sealed record QuestionItem(NormalQuestion Question)
{
    public string FoundIn => $"Found in: {Question.FoundIn}";
}

public sealed record SettledRow(string Key, string Title, string Status, FindingResolution Resolution);

/// <summary>
/// The Problems tab: what to look at, questions only the user can answer, and what was already dealt with. The dashboard
/// loads the data for both, so they never disagree.
/// </summary>
/// <param name="write">Saves something to the history; false if it failed (the dashboard shows why).</param>
/// <param name="reload">Applies the new answers to both tabs.</param>
public sealed partial class ProblemsViewModel(Func<Action<HistoryStore>, Task<bool>> write, Func<Task> reload) : ObservableObject
{
    private Action<HistoryStore>? _undo;
    private bool _shownBefore;

    public ObservableCollection<ProblemItem> Problems { get; } = [];

    public ObservableCollection<QuestionItem> Questions { get; } = [];

    public ObservableCollection<SettledRow> Settled { get; } = [];

    [ObservableProperty]
    public partial string TabHeader { get; set; } = "Problems";

    [ObservableProperty]
    public partial string Verdict { get; set; } = "Reading the system's logs...";

    [ObservableProperty]
    public partial string Subtitle { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Checked { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool HasNoProblems { get; set; }

    [ObservableProperty]
    public partial bool HasQuestions { get; set; }

    [ObservableProperty]
    public partial bool HasSettled { get; set; }

    [ObservableProperty]
    public partial string SettledHeader { get; set; } = string.Empty;

    /// <summary>What was just marked, shown with an Undo button until the next change.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLastAction))]
    public partial string? LastAction { get; set; }

    public bool HasLastAction => LastAction is not null;

    public void Show(ProblemReview review, string verdict, string subtitle, string checkedText, bool hasCrashFiles, Func<CrashRow, CrashRowItem> toRow)
    {
        // Cards the user opened stay open; the first time, the most important one is.
        var open = Problems.Where(p => p.IsExpanded).Select(p => p.Problem.Id).ToHashSet(StringComparer.Ordinal);
        var items = review.Problems
            .Select((p, i) => new ProblemItem(p, p.Crashes.Select(toRow).ToList(), hasCrashFiles) { IsExpanded = _shownBefore ? open.Contains(p.Id) : i == 0 })
            .ToList();
        _shownBefore = true;

        Replace(Problems, items);
        Replace(Questions, review.Questions.Select(q => new QuestionItem(q)));
        Replace(Settled, review.Settled.Select(s => new SettledRow(s.Resolution.Key, s.Title, StatusOf(s.Resolution), s.Resolution)));
        TabHeader = items.Count == 0 ? "Problems" : $"Problems ({items.Count})";
        (Verdict, Subtitle, Checked) = (verdict, subtitle, checkedText);
        HasNoProblems = items.Count == 0;
        HasQuestions = Questions.Count > 0;
        HasSettled = Settled.Count > 0;
        SettledHeader = $"Fixed, ignored and normal ({Settled.Count})";
    }

    [RelayCommand]
    private Task MarkFixedAsync(ProblemItem item) =>
        SettleAsync(item.Problem.Id, item.Problem.Keys, ResolutionKind.Resolved, $"Marked as fixed: {item.Problem.Title}. If it happens again, it comes back here.");

    [RelayCommand]
    private Task IgnoreAsync(ProblemItem item) =>
        SettleAsync(item.Problem.Id, item.Problem.Keys, ResolutionKind.Ignored, $"Ignored: {item.Problem.Title}. It won't be listed again.");

    [RelayCommand]
    private Task MarkNormalAsync(QuestionItem item) =>
        SettleAsync(item.Question.Id, item.Question.Keys, ResolutionKind.Ignored, $"Marked as normal: {item.Question.Title}. SystemTrace won't ask about it again.");

    [RelayCommand]
    private async Task MarkNotNormalAsync(QuestionItem item)
    {
        var id = item.Question.Id;
        if (await write(store => ProblemLoader.SetNotNormal(store, id, true)))
        {
            _undo = store => ProblemLoader.SetNotNormal(store, id, false);
            LastAction = $"Added to your problems: {item.Question.Title}.";
            await reload();
        }
    }

    [RelayCommand]
    private async Task UndoAsync()
    {
        if (_undo is { } undo && await write(undo))
        {
            _undo = null;
            LastAction = null;
            await reload();
        }
    }

    [RelayCommand]
    private async Task RestoreAsync(SettledRow row)
    {
        if (await write(store => store.RemoveResolution(row.Key)))
        {
            _undo = store => store.SetResolution(row.Resolution);
            LastAction = $"Listed again if it's still there: {row.Title}.";
            await reload();
        }
    }

    private async Task SettleAsync(string id, IReadOnlyList<string> keys, ResolutionKind kind, string message)
    {
        Action<HistoryStore>? undo = null;
        if (await write(store => undo = ProblemLoader.Settle(store, id, keys, kind, DateTimeOffset.Now)))
        {
            _undo = undo;
            LastAction = message;
            await reload();
        }
    }

    private static string StatusOf(FindingResolution r) =>
        (r.Kind == ResolutionKind.Ignored ? "Ignored or normal since " : "Fixed on ") + ProblemBuilder.Day(r.ResolvedAt) + (r.Note is null ? string.Empty : $": {r.Note}");

    private static void Replace<T>(ObservableCollection<T> collection, IEnumerable<T> items)
    {
        collection.Clear();
        foreach (var item in items)
        {
            collection.Add(item);
        }
    }
}
