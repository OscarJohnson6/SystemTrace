using System.Runtime.Versioning;

namespace SystemTrace.Windows;

/// <summary>
/// Detects when this process's writes to %LOCALAPPDATA% are redirected into a packaged (MSIX) app's private
/// folder, for example because it was started from a terminal inside such an app. This process and others
/// then see different files at the same path, without any error.
/// </summary>
/// <remarks>
/// Asking Windows for the process's package identity is not enough: a process can leave the package's
/// identity yet still inherit its file redirection (verified with Claude's desktop app, where
/// GetCurrentPackageFamilyName reports no package while writes are redirected). So this tests it directly.
/// </remarks>
[SupportedOSPlatform("windows")]
public static class AppDataRedirection
{
    /// <summary>
    /// Writes a marker file into <paramref name="folder"/> through its normal path, then looks for it in every
    /// package's redirected AppData. The marker is deleted straight away.
    /// </summary>
    /// <param name="folder">A folder under %LOCALAPPDATA%, e.g. the history database's folder.</param>
    /// <returns>Where writes to that folder actually go, or null if they are not redirected (or it can't tell).</returns>
    public static string? FindRedirectedFolder(string folder)
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var fullFolder = Path.GetFullPath(folder);
        if (!fullFolder.StartsWith(localAppData + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var relative = Path.GetRelativePath(localAppData, fullFolder);
        var marker = $".systemtrace-redirect-check-{Guid.NewGuid():N}";
        var markerPath = Path.Combine(fullFolder, marker);
        try
        {
            Directory.CreateDirectory(fullFolder);
            File.WriteAllBytes(markerPath, []);

            foreach (var package in Directory.EnumerateDirectories(Path.Combine(localAppData, "Packages")))
            {
                var candidate = Path.Combine(package, "LocalCache", "Local", relative);
                if (File.Exists(Path.Combine(candidate, marker)))
                {
                    return candidate;
                }
            }

            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
        finally
        {
            try
            {
                File.Delete(markerPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A leftover empty marker file is harmless.
            }
        }
    }
}
