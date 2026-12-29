namespace SystemTrace.Linux;

internal static class SysFs
{
    // Missing or unreadable files are expected (containers, non-x86, restricted sysfs):
    // treat them as "unavailable" rather than failing the whole collection.
    public static string? ReadOrNull(string path)
    {
        try
        {
            return File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static IReadOnlyList<string> Folders(string path) => List(() => Directory.GetDirectories(path));

    public static IReadOnlyList<string> Files(string path, string pattern) => List(() => Directory.GetFiles(path, pattern));

    private static string[] List(Func<string[]> read)
    {
        try
        {
            return read().Order(StringComparer.Ordinal).ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    public static async Task<string?> ReadOrNullAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            return await File.ReadAllTextAsync(path, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
