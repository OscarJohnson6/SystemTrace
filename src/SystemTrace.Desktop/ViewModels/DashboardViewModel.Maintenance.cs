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

    public bool HasStorageNotice => !string.IsNullOrEmpty(StorageNotice);

    /// <summary>Raised when the app should close; the App class owns closing the window.</summary>
    public event EventHandler? ShutdownRequested;

    /// <summary>Set by "Delete all data": the App deletes the database after everything has closed it.</summary>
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

    /// <summary>
    /// Deletes the copied dumps, debugger and symbols, then closes the app and deletes the history database. The
    /// database goes last, after the window has closed and recording has stopped, because it can't be deleted while open.
    /// The folders go first, while the window can still say so if one is in use.
    /// </summary>
    [RelayCommand]
    private async Task DeleteAllDataAsync()
    {
        IsSettingsOpen = false;
        try
        {
            await Task.Run(() => DataRemoval.DeleteFolders(_historyPath));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status = $"Couldn't delete everything, so the history was kept: {ex.Message} Try again when no dump is being analyzed.";
            return;
        }

        DeleteDataOnExit = true;
        ShutdownRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Called by the App after shutdown: deletes the database if the user asked for it.</summary>
    public void DeleteDataIfRequested()
    {
        if (DeleteDataOnExit)
        {
            HistoryStore.DeleteDatabase(_historyPath);
        }
    }
}
