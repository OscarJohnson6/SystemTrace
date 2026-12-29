using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SystemTrace.Core;
using SystemTrace.Core.Analysis;
using SystemTrace.Services;
using SystemTrace.Storage;

namespace SystemTrace.Desktop.ViewModels;

public sealed record AgeOption(string Label, int Months);

// Settings: making the history smaller. Both buttons first say exactly what would go, because none of it can be collected again.
public sealed partial class DashboardViewModel
{
    private Action<HistoryStore>? _cleanup;

    public IReadOnlyList<AgeOption> AgeOptions { get; } = [new("Older than 1 year", 12), new("Older than 6 months", 6), new("Older than 3 months", 3)];

    [ObservableProperty]
    public partial AgeOption SelectedAge { get; set; }

    [ObservableProperty]
    public partial string HistorySize { get; set; } = string.Empty;

    /// <summary>What is about to be deleted, waiting for a yes.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsConfirmingCleanup))]
    public partial string? CleanupQuestion { get; set; }

    public bool IsConfirmingCleanup => CleanupQuestion is not null;

    [ObservableProperty]
    public partial string? CleanupResult { get; set; }

    partial void OnSelectedAgeChanged(AgeOption value) => CleanupQuestion = null;

    [RelayCommand]
    private async Task AskDeleteEventsAsync()
    {
        CleanupResult = null;
        var before = DateTimeOffset.Now.AddMonths(-SelectedAge.Months);
        var count = 0L;
        if (!await TryWriteAsync(store => count = store.CountEvents(before)))
        {
            CleanupResult = Status;
            return;
        }

        var day = ProblemBuilder.Day(before) + before.ToString(", yyyy", CultureInfo.InvariantCulture);
        if (count == 0)
        {
            CleanupResult = $"There are no events from before {day}.";
            return;
        }

        _cleanup = store => store.DeleteEvents(before);
        CleanupQuestion = string.Create(CultureInfo.InvariantCulture, $"Delete {count:N0} events from before {day}? Crashes from then disappear too. This can't be undone.");
    }

    [RelayCommand]
    private void AskDeleteRecordings()
    {
        CleanupResult = null;
        if (Recordings.IsRecording || !Recordings.HasSessions)
        {
            CleanupResult = Recordings.IsRecording ? "Stop the recording first." : "There are no recordings.";
            return;
        }

        _cleanup = store => store.DeleteAllRecordings();
        CleanupQuestion = $"Delete all {Recordings.Sessions.Count} {(Recordings.Sessions.Count == 1 ? "recording" : "recordings")}? This can't be undone.";
    }

    [RelayCommand]
    private void CancelCleanup() => (_cleanup, CleanupQuestion) = (null, null);

    [RelayCommand]
    private async Task ConfirmCleanupAsync()
    {
        CleanupQuestion = null;
        if (_cleanup is not { } cleanup)
        {
            return;
        }

        _cleanup = null;
        if (Recordings.IsRecording || RefreshCommand.IsRunning)
        {
            CleanupResult = "Nothing was deleted: wait until the recording or refresh is done.";
            return;
        }

        if (!await TryWriteAsync(cleanup))
        {
            CleanupResult = Status;
            return;
        }

        CleanupResult = "Deleted.";
        HistorySize = SizeText();
        await Recordings.ShowNothingAsync();
        await RefreshCommand.ExecuteAsync(null);
    }

    private string SizeText() => $"The history takes up {ByteSize.Text(SizeOnDisk())}.";

    // With the write-ahead log, which holds what hasn't been moved into the main file yet.
    private long SizeOnDisk() =>
        new[] { _historyPath, _historyPath + "-wal" }.Select(p => new FileInfo(p)).Where(f => f.Exists).Sum(f => f.Length);
}
