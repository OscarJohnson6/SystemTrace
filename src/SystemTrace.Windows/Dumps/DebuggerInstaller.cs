using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.Versioning;

namespace SystemTrace.Windows.Dumps;

/// <summary>How a request to install WinDbg ended.</summary>
public enum DebuggerInstallOutcome
{
    /// <summary>winget ran and reported success.</summary>
    Installed,

    /// <summary>winget ran but reported a failure, or the window was closed before it finished.</summary>
    Failed,

    /// <summary>winget isn't available, so the Microsoft Store page was opened instead.</summary>
    OpenedStore,
}

/// <summary>
/// Installs WinDbg, Microsoft's debugger, on request. SystemTrace doesn't ship it (it's about 100 MB and most people
/// never need it), so the full dump analysis stays an optional extra.
/// </summary>
/// <remarks>
/// winget runs in its own visible console window, so the person sees exactly what's installed and answers winget's
/// own questions (such as accepting Microsoft's license terms) themselves. SystemTrace never accepts them on their behalf.
/// </remarks>
public static class DebuggerInstaller
{
    public const string WingetCommand = "winget install --id Microsoft.WinDbg --exact --source winget";

    // WinDbg's Microsoft Store page, the fallback when winget is missing (older Windows 10 installs).
    private const string StoreLink = "ms-windows-store://pdp/?ProductId=9PGJGD53TN86";

    /// <param name="copiedEngineFolder">SystemTrace's debugger folder, used to check afterwards whether WinDbg is found.</param>
    [SupportedOSPlatform("windows")]
    public static async Task<DebuggerInstallOutcome> InstallAsync(string copiedEngineFolder, CancellationToken cancellationToken = default)
    {
        Process? process = null;
        if (WingetExists())
        {
            try
            {
                // Through cmd so the window stays open at the end ("pause") and the result can be read.
                process = Process.Start(new ProcessStartInfo
                {
                    // The full path: a bare "cmd.exe" could run a file of that name from the current folder.
                    FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                    Arguments = $"/c \"{WingetCommand} & pause\"",
                    UseShellExecute = true,
                });
            }
            catch (Win32Exception)
            {
                process = null;
            }
        }

        if (process is null)
        {
            Process.Start(new ProcessStartInfo(StoreLink) { UseShellExecute = true })?.Dispose();
            return DebuggerInstallOutcome.OpenedStore;
        }

        using (process)
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }

        // cmd's exit code is pause's, not winget's, so check the result directly: is WinDbg there now?
        return WindowsDebugger.Find(copiedEngineFolder) is { Ready: not null } or { WinDbgPackageFolder: not null }
            ? DebuggerInstallOutcome.Installed
            : DebuggerInstallOutcome.Failed;
    }

    // winget is an app execution alias in %LOCALAPPDATA%\Microsoft\WindowsApps.
    private static bool WingetExists()
    {
        var alias = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "winget.exe");
        return File.Exists(alias);
    }
}
