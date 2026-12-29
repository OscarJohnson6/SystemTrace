namespace SystemTrace.Services;

/// <summary>
/// Paths as shown on screen. The history sits in the user's profile folder, so writing its path out would put the
/// account name in every screenshot.
/// </summary>
public static class DisplayPath
{
    /// <summary>C:\Users\name\AppData\Local\SystemTrace\history.db → %LOCALAPPDATA%\SystemTrace\history.db; on Linux ~/...</summary>
    public static string Shorten(string path)
    {
        var (folder, shortName) = PlatformServices.Current.UserFolder;
        return Shorten(path, folder, shortName);
    }

    internal static string Shorten(string path, string folder, string shortName) =>
        folder.Length > 0
        && path.StartsWith(folder, StringComparison.OrdinalIgnoreCase)
        && path.Length > folder.Length
        && (path[folder.Length] is '\\' or '/')
            ? shortName + path[folder.Length..]
            : path;
}
