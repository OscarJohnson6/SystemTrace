using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SystemTrace.Core.Models;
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

    [ObservableProperty]
    public partial bool IsWipeOpen { get; set; }

    /// <summary>Hides a known, harmless finding for good. Unlike resolving, it is never flagged RECURRED.</summary>
    [RelayCommand]
    private async Task IgnoreAsync(FindingItem item)
    {
        var resolution = new FindingResolution(item.Key, DateTimeOffset.Now, null) { Kind = ResolutionKind.Ignored };
        if (await TryWriteAsync(store => store.SetResolution(resolution)))
        {
            await RefreshCommand.ExecuteAsync(null);
            Status = $"Ignoring [{item.ShortId}]. It's still collected and charted, but hidden and never flagged. \"Show resolved and ignored\" lists it again.";
        }
    }

    [RelayCommand]
    private void OpenWipe() => IsWipeOpen = true;

    [RelayCommand]
    private void CancelWipe() => IsWipeOpen = false;

    /// <summary>Makes every finding active again; collected history, recordings and notes are kept.</summary>
    [RelayCommand]
    private async Task ClearResolutionsAsync()
    {
        var removed = 0;
        IsWipeOpen = false;
        if (await TryWriteAsync(store => removed = store.ClearResolutions()))
        {
            await RefreshCommand.ExecuteAsync(null);
            Status = $"Removed {removed} resolution(s) and ignore(s). Every finding is active again.";
        }
    }

    /// <summary>
    /// Closes the app and deletes the history database. Deleting happens after the window has closed and
    /// recording has stopped, because SQLite can't delete a database that's still open.
    /// </summary>
    [RelayCommand]
    private void DeleteAllData()
    {
        IsWipeOpen = false;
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
