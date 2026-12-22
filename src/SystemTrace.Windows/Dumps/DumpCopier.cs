using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace SystemTrace.Windows.Dumps;

/// <summary>
/// Copies Windows' crash dumps somewhere SystemTrace can read them. %SystemRoot%\Minidump is readable only by
/// administrators, so a second instance of this program, started with a UAC prompt, reads the *.dmp files from that one
/// folder, sends them through a pipe and exits. It never writes a file; saving them is done here, unelevated.
/// </summary>
[SupportedOSPlatform("windows")]
public static class DumpCopier
{
    /// <summary>The command-line switch that makes an instance of the app do only the elevated reading.</summary>
    public const string ElevatedSwitch = "--copy-crash-dumps-elevated";

    private const int ErrorCancelled = 1223;

    private const int ConnectTimeoutMilliseconds = 10_000;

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
    /// Starts the administrator helper, receives the dumps it reads through a pipe, and saves them here, without
    /// administrator rights. Windows shows the UAC prompt; nothing is copied if it's declined.
    /// </summary>
    /// <returns>Null on success, otherwise what went wrong, in words.</returns>
    public static async Task<string?> CopyElevatedAsync(string destination, CancellationToken cancellationToken)
    {
        var program = Environment.ProcessPath ?? throw new InvalidOperationException("Can't find this program's executable.");
        var pipeName = Guid.NewGuid().ToString("N");
        using var pipe = CreatePipe(pipeName);
        try
        {
            using var helper = Process.Start(new ProcessStartInfo(program)
            {
                UseShellExecute = true, // Required for Verb = "runas", which is what asks for elevation.
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
                Arguments = $"{ElevatedSwitch} {pipeName}",
            }) ?? throw new InvalidOperationException("The copy didn't start.");

            // If the helper ends without connecting, stop waiting for it.
            var exited = helper.WaitForExitAsync(cancellationToken);
            var connected = pipe.WaitForConnectionAsync(cancellationToken);
            await Task.WhenAny(connected, exited);
            if (!pipe.IsConnected && !connected.IsCompletedSuccessfully)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return $"The copy failed (exit code {helper.ExitCode}).";
            }

            // Closing the pipe is what interrupts a read in progress when the user cancels.
            using (cancellationToken.Register(pipe.Dispose))
            {
                await Task.Run(() => DumpTransfer.Receive(pipe, destination), CancellationToken.None);
            }

            await exited;
            return helper.ExitCode == 0 ? null : $"The copy failed (exit code {helper.ExitCode}).";
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
        {
            return "Administrator permission was declined, so no dumps were copied.";
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or UnauthorizedAccessException or InvalidDataException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return $"The copy failed: {ex.Message}";
        }
    }

    /// <summary>
    /// The administrator helper's whole job: read the minidumps and send them to the app that started it. It never
    /// writes, deletes or changes a file. MEMORY.DMP isn't in this folder and is left out: it can be as large as RAM.
    /// </summary>
    /// <returns>The process exit code: 0 on success.</returns>
    public static int RunElevatedHelper(string pipeName)
    {
        // Only a name this app generates; anything else isn't a request from it.
        if (!Guid.TryParseExact(pipeName, "N", out _))
        {
            return 2;
        }

        try
        {
            // Anonymous: whoever is on the other end can't act with this process's administrator rights.
            using var pipe = new NamedPipeClientStream(
                ".", pipeName, PipeDirection.InOut, PipeOptions.None, TokenImpersonationLevel.Anonymous);
            pipe.Connect(ConnectTimeoutMilliseconds);
            DumpTransfer.Send(pipe, new DirectoryInfo(MinidumpFolder));
            return 0;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or TimeoutException)
        {
            return 1;
        }
    }

    // Open to this user and to administrators only: on an account without administrator rights, the UAC prompt runs
    // the helper as a different user. FirstPipeInstance fails if another program already took the name.
    internal static NamedPipeServerStream CreatePipe(string name)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(identity.User!, PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(
            name,
            PipeDirection.InOut,
            maxNumberOfServerInstances: 1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance,
            inBufferSize: 0,
            outBufferSize: 0,
            security);
    }
}
