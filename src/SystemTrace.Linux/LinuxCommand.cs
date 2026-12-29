using System.ComponentModel;
using System.Diagnostics;

namespace SystemTrace.Linux;

/// <summary>Runs one of the system's own tools that only print something. The only place Linux code starts a program.</summary>
internal static class LinuxCommand
{
    /// <exception cref="Win32Exception">The tool isn't installed (.NET uses this exception on Linux too).</exception>
    public static async Task<(int ExitCode, string Output, string Errors)> RunAsync(
        string program, IEnumerable<string> arguments, CancellationToken cancellationToken)
    {
        using var process = Start(program, arguments);
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var errors = process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);
            return (process.ExitCode, await output, await errors);
        }
        catch (OperationCanceledException)
        {
            process.Kill();
            throw;
        }
    }

    /// <summary>Keeps a tool running that prints a line whenever something happens, until disposed.</summary>
    /// <param name="onLine">Called on a background thread.</param>
    /// <exception cref="Win32Exception">The tool isn't installed.</exception>
    public static IDisposable Follow(string program, IEnumerable<string> arguments, Action onLine)
    {
        var process = Start(program, arguments);
        process.OutputDataReceived += (_, line) =>
        {
            if (line.Data is not null) // Null marks the end of the output.
            {
                onLine();
            }
        };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine(); // Not used, but a full pipe would make the tool wait forever.
        return new Follower(process);
    }

    private static Process Start(string program, IEnumerable<string> arguments)
    {
        var start = new ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        // English messages and one date format, whatever this PC's language and time zone.
        start.Environment["LC_ALL"] = "C";
        start.Environment["TZ"] = "UTC";
        return Process.Start(start) ?? throw new Win32Exception();
    }

    private sealed class Follower(Process process) : IDisposable
    {
        public void Dispose()
        {
            process.Kill(); // Does nothing if it already ended.
            process.Dispose();
        }
    }
}
