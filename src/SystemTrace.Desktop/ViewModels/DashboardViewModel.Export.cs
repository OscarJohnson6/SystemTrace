using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SystemTrace.Services;
using SystemTrace.Storage;

namespace SystemTrace.Desktop.ViewModels;

// Exporting the JSON report for the period being shown, the same file the CLI's "report" command writes.
public sealed partial class DashboardViewModel
{
    /// <summary>
    /// Asks the user where to save, given a suggested file name; returns the chosen path or null if cancelled.
    /// Set by the window: a save dialog is the View's job, deciding what to write is the ViewModel's.
    /// </summary>
    public Func<string, Task<string?>>? ChooseSavePath { get; set; }

    /// <summary>Replace the machine name and user name everywhere in the report, including file paths.</summary>
    [ObservableProperty]
    public partial bool ExportRedacted { get; set; }

    [RelayCommand]
    private async Task ExportAsync(CancellationToken cancellationToken)
    {
        if (ChooseSavePath is null || await ChooseSavePath(ReportExporter.DefaultFileName(DateTimeOffset.Now)) is not { } path)
        {
            return;
        }

        IsBusy = true;
        Status = "Writing report...";
        try
        {
            var (since, until) = CurrentWindow();
            var redact = ExportRedacted;
            var result = await Task.Run(
                async () =>
                {
                    using var store = HistoryStore.Open(_historyPath);
                    return await ReportExporter.ExportAsync(store, since, until, path, redact, cancellationToken);
                },
                cancellationToken);

            Status = result is null
                ? "Reports need event collection, which is not implemented on this platform yet."
                : $"Saved report to {result.Path} ({result.Bytes / 1024.0:F0} KB)."
                  + (redact ? " Machine and user names were replaced with [redacted]." : " It contains your machine name, user name and file paths.");
        }
#pragma warning disable CA1031 // The UI boundary: any failure is shown to the user instead of crashing the app.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Status = $"Export failed: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }
}
