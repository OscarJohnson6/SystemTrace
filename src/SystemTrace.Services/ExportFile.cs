using System.Text;
using SystemTrace.Core.Reporting;

namespace SystemTrace.Services;

/// <summary>
/// The one place exports are written. Reports, recordings and scans all go through here, so an export can't be added
/// without its caller deciding whether names are hidden, and hiding them works the same way in each.
/// </summary>
internal static class ExportFile
{
    /// <param name="redact">Replace the machine name and user name everywhere, including file paths.</param>
    public static async Task<(string Path, long Bytes)> WriteAsync<T>(
        T document, string path, bool redact, CancellationToken cancellationToken)
    {
        var json = ReportExporter.Serialize(document);
        if (redact)
        {
            json = ReportRedactor.Redact(json, IdentifyingNames());
        }

        var fullPath = Path.GetFullPath(path);
        await File.WriteAllTextAsync(fullPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), cancellationToken);
        return (fullPath, new FileInfo(fullPath).Length);
    }

    private static IEnumerable<string?> IdentifyingNames() =>
    [
        Environment.MachineName,
        Environment.UserName,
        // The profile folder can differ from the account name (e.g. a renamed account).
        Path.GetFileName(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)),
    ];
}
