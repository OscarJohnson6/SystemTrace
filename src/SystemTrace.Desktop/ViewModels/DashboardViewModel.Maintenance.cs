using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SystemTrace.Core.Models;
using SystemTrace.Services;
using SystemTrace.Storage;

namespace SystemTrace.Desktop.ViewModels;

// Ignoring findings, clearing resolutions, deleting all data, and the AppData redirection notice.
// "partial" means this is the same class as DashboardViewModel.cs, split across files by topic.
public sealed partial class DashboardViewModel
{
    /// <summary>
    /// Set when the history is in a packaged app's private AppData copy; empty when it isn't. Computed once,
    /// on the first refresh's background thread, because the check writes and looks for a marker file.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStorageNotice))]
    public partial string? StorageNotice { get; set; }

    /// <summary>Set while the history can't be saved to, after each refresh; null as soon as it can again.</summary>
    [ObservableProperty]
    public partial string? NotSavedNotice { get; set; }

    public bool HasStorageNotice => !string.IsNullOrEmpty(StorageNotice);

    /// <summary>Raised when the app should close; the App class owns closing the window.</summary>
    public event EventHandler? ShutdownRequested;

    /// <summary>Set once "Delete all data" has deleted everything, so the App checks again after closing.</summary>
    public bool DeleteDataOnExit { get; private set; }

    public string HistoryPath => _historyPath;

    /// <summary>Opened with --history-db: nothing done here touches the real history, so the window says so.</summary>
    public bool IsTestDatabase =>
        !string.Equals(Path.GetFullPath(_historyPath), Path.GetFullPath(HistoryStore.DefaultPath), StringComparison.OrdinalIgnoreCase);

    public string WindowTitle => IsTestDatabase ? "SystemTrace (test database)" : "SystemTrace";

    [ObservableProperty]
    public partial bool IsSettingsOpen { get; set; }

    /// <summary>Exactly what "Delete all data" removes, one path per line.</summary>
    [ObservableProperty]
    public partial string DataToDelete { get; set; } = string.Empty;

    [RelayCommand]
    private void OpenSettings()
    {
        DataToDelete = string.Join(Environment.NewLine, DataRemoval.Folders(_historyPath).Prepend(_historyPath));
        HistorySize = SizeText();
        (CleanupQuestion, CleanupResult) = (null, null);
        IsSettingsOpen = true;
    }

    [RelayCommand]
    private void CloseSettings() => IsSettingsOpen = false;

    /// <summary>Makes every finding active again; collected history, recordings and notes are kept.</summary>
    [RelayCommand]
    private async Task ClearResolutionsAsync()
    {
        var removed = 0;
        IsSettingsOpen = false;
        if (await TryWriteAsync(store => removed = ProblemLoader.ClearAnswers(store)))
        {
            await RefreshCommand.ExecuteAsync(null);
            Status = $"Removed {removed} resolution(s) and ignore(s). Every finding is active again.";
        }
    }

    /// <summary>How long "Delete all data" waits for running work, e.g. an administrator prompt nobody answers.</summary>
    internal TimeSpan StopTimeout { get; set; } = TimeSpan.FromSeconds(20);

    /// <summary>
    /// Stops everything that uses the history, deletes it all, then closes the app. It deletes while the window is still
    /// open, so it can say so if something is in the way.
    /// </summary>
    [RelayCommand]
    private async Task DeleteAllDataAsync()
    {
        IsSettingsOpen = false;
        Status = "Stopping what's running, then deleting everything...";
        if (!await StopEverythingAsync())
        {
            Status = "Nothing was deleted, because something is still running, such as a crash dump analysis or an administrator prompt. Try again when it's done.";
            OnSelectedRefreshChanged(SelectedRefresh); // Watch the logs again.
            return;
        }

        try
        {
            await DeleteAllFilesAsync();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status = File.Exists(_historyPath)
                ? $"Nothing was deleted: {ex.Message} Is SystemTrace open a second time?"
                : $"The history was deleted, but not everything stored beside it: {ex.Message}";
            OnSelectedRefreshChanged(SelectedRefresh);
            return;
        }

        DeleteDataOnExit = true;
        ShutdownRequested?.Invoke(this, EventArgs.Empty);
    }

    // The window's own short reads, such as listing the recording that just ended, may still have the history open for a moment.
    private async Task DeleteAllFilesAsync()
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await Task.Run(() => DataRemoval.DeleteAll(_historyPath));
                return;
            }
            catch (IOException) when (attempt < 15)
            {
                await Task.Delay(200);
            }
        }
    }

    /// <returns>False if something didn't stop in time.</returns>
    private async Task<bool> StopEverythingAsync()
    {
        StopWatching();
        SystemTab.RunScanCommand.Cancel();
        AnalyzeDumpsCommand.Cancel();
        var running = new[]
        {
            Recordings.StopRecordingCommand.ExecuteAsync(null),
            SystemTab.RunScanCommand.ExecutionTask,
            AnalyzeDumpsCommand.ExecutionTask,
            RefreshCommand.ExecutionTask,
        };
        try
        {
            await Task.WhenAll(running.OfType<Task>()).WaitAsync(StopTimeout);
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
    }

    /// <summary>
    /// Called by the App after shutdown. Everything is gone by then, unless something small, such as a saved setting,
    /// created the history again while the window was closing.
    /// </summary>
    public void DeleteDataIfRequested()
    {
        if (!DeleteDataOnExit)
        {
            return;
        }

        try
        {
            HistoryStore.DeleteDatabase(_historyPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The user's data is already deleted, and there's no window left to report an empty leftover in.
        }
    }
}
