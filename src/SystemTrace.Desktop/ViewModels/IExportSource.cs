using SystemTrace.Storage;

namespace SystemTrace.Desktop.ViewModels;

/// <summary>
/// What a tab can export. The window has one Export button and asks the current tab for these, so saving, hiding
/// personal details and showing errors are written once and work the same for each.
/// </summary>
public interface IExportSource
{
    /// <summary>What is exported, in a word: "report" makes "Export report..." and "Save report...".</summary>
    string ExportNoun { get; }

    /// <summary>What the file contains and what it's good for.</summary>
    string ExportDescription { get; }

    /// <summary>Something is shown that can be exported.</summary>
    bool CanExport { get; }

    /// <summary>
    /// Fixes what will be exported at the moment the button is pressed; null if nothing is shown. The tab can change
    /// while the save dialog is open (a scan finishes and is shown), and the file must still match its name.
    /// </summary>
    PreparedExport? PrepareExport();
}

/// <param name="WriteAsync">Writes the file and returns what was saved, in a sentence. Runs on a background thread.</param>
public sealed record PreparedExport(string SuggestedFileName, WriteExport WriteAsync);

/// <param name="store">The open history; the caller closes it.</param>
public delegate Task<string> WriteExport(HistoryStore store, string path, bool hidePersonalDetails, CancellationToken cancellationToken);
