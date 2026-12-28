using System.Text;
using SystemTrace.Core.Reporting;
using SystemTrace.Storage;

namespace SystemTrace.Services;

/// <summary>
/// The one place exports are written. Reports, recordings and scans all go through here, so an export can't be added
/// without its caller deciding whether personal details are hidden, and hiding them works the same way in each.
/// </summary>
internal static class ExportFile
{
    /// <param name="store">The history the document came from; it remembers names this PC had earlier.</param>
    /// <param name="redact">Hide personal details; see <see cref="ReportRedactor"/>.</param>
    /// <param name="omitNulls">Leave out fields without a value; the document's definitions must say what a missing field means.</param>
    public static async Task<(string Path, long Bytes)> WriteAsync<T>(
        T document, string path, HistoryStore store, bool redact, CancellationToken cancellationToken, bool omitNulls = false)
    {
        var json = omitNulls ? ReportExporter.SerializeWithoutNulls(document) : ReportExporter.Serialize(document);
        if (redact)
        {
            json = ReportRedactor.Redact(json, IdentifyingNames(store));
        }

        json = JsonLayout.Format(json);
        var fullPath = Path.GetFullPath(path);
        await File.WriteAllTextAsync(fullPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), cancellationToken);
        return (fullPath, new FileInfo(fullPath).Length);
    }

    private static IEnumerable<string?> IdentifyingNames(HistoryStore store) =>
    [
        // A renamed PC, or a history copied from another one: today's name alone would leave the old one visible.
        .. store.GetSnapshots().Select(s => store.LoadSnapshot(s.Id)?.System.MachineName),
        Environment.MachineName,
        Environment.UserName,
        // The profile folder can differ from the account name (e.g. a renamed account).
        Path.GetFileName(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)),
    ];
}
