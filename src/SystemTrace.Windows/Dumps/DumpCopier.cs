using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.Versioning;

namespace SystemTrace.Windows.Dumps;

/// <summary>
/// Copies Windows' crash dumps somewhere SystemTrace can read them. %SystemRoot%\Minidump is readable only by
/// administrators, so the copy runs in a second instance of this program started with a UAC prompt; that instance
/// does nothing but copy *.dmp files from that one folder, then exits. Everything else stays unelevated.
/// </summary>
[SupportedOSPlatform("windows")]
public static class DumpCopier
{
    /// <summary>The command-line switch that makes an instance of the app do only the elevated copy.</summary>
    public const string ElevatedSwitch = "--copy-crash-dumps-elevated";

    private const int ErrorCancelled = 1223;

    public static string MinidumpFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Minidump");

    /// <summary>Dumps in the Minidump folder without an identical copy (same name and size) in <paramref name="destination"/>.</summary>
    /// <returns>Null if the folder can't be listed.</returns>
    public static IReadOnlyList<string>? NotYetCopied(string destination)
    {
        try
        {
            var folder = new DirectoryInfo(MinidumpFolder);
            if (!folder.Exists)
            {
                return [];
            }

            return folder.GetFiles("*.dmp")
                .Where(f => new FileInfo(Path.Combine(destination, f.Name)) is not { Exists: true } copy || copy.Length != f.Length)
                .Select(f => f.Name)
                .ToList();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    /// <summary>
    /// Starts the elevated copy and waits for it. Windows shows the UAC prompt; nothing is copied if it's declined.
    /// </summary>
    /// <returns>Null on success, otherwise what went wrong, in words.</returns>
    public static async Task<string?> CopyElevatedAsync(string destination, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(destination);
        var start = new ProcessStartInfo(Environment.ProcessPath ?? throw new InvalidOperationException("Can't find this program's executable."))
        {
            UseShellExecute = true, // Required for Verb = "runas", which is what asks for elevation.
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden,
            Arguments = $"{ElevatedSwitch} \"{destination.TrimEnd('\\')}\"",
        };

        try
        {
            using var process = Process.Start(start) ?? throw new InvalidOperationException("The copy didn't start.");
            await process.WaitForExitAsync(cancellationToken);
            return process.ExitCode == 0 ? null : $"The copy failed (exit code {process.ExitCode}).";
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
        {
            return "Administrator permission was declined, so no dumps were copied.";
        }
    }

    /// <summary>
    /// The elevated instance's whole job. Copies new or changed minidumps into <paramref name="destination"/>; never
    /// deletes or changes anything in the Windows folder. MEMORY.DMP is left out: it can be as large as RAM.
    /// </summary>
    /// <returns>The process exit code: 0 on success.</returns>
    public static int RunElevatedCopy(string destination)
    {
        try
        {
            Directory.CreateDirectory(destination);
            foreach (var file in new DirectoryInfo(MinidumpFolder).GetFiles("*.dmp"))
            {
                var target = new FileInfo(Path.Combine(destination, file.Name));
                if (!target.Exists || target.Length != file.Length)
                {
                    file.CopyTo(target.FullName, overwrite: true);
                    File.SetLastWriteTimeUtc(target.FullName, file.LastWriteTimeUtc);
                }
            }

            return 0;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return 1;
        }
    }
}
