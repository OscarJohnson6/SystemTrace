namespace SystemTrace.Services;

/// <summary>
/// Paths as shown on screen. The history sits in the user's profile folder, so writing its path out would put the
/// account name in every screenshot.
/// </summary>
public static class DisplayPath
{
    /// <summary>C:\Users\name\AppData\Local\SystemTrace\history.db → %LOCALAPPDATA%\SystemTrace\history.db, which File Explorer also opens.</summary>
    public static string Shorten(string path) => OperatingSystem.IsWindows()
        ? Shorten(path, Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "%LOCALAPPDATA%")
        : Shorten(path, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "~");

    internal static string Shorten(string path, string folder, string shortName) =>
        folder.Length > 0
        && path.StartsWith(folder, StringComparison.OrdinalIgnoreCase)
        && path.Length > folder.Length
        && (path[folder.Length] is '\\' or '/')
            ? shortName + path[folder.Length..]
            : path;
}
