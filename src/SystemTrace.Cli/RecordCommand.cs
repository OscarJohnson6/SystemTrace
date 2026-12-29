using System.Globalization;
using SystemTrace.Core.Models;
using SystemTrace.Services;
using SystemTrace.Storage;

namespace SystemTrace.Cli;

/// <summary>'systemtrace record': a live recording without the desktop app, e.g. on a server, a Pi or in a container.</summary>
internal static class RecordCommand
{
    // Progress<T> would deliver reports out of order on pool threads; the final status must be the last one kept.
    private sealed class LatestStatus : IProgress<RecorderStatus>
    {
        private RecorderStatus? _value;

        public RecorderStatus? Value => Volatile.Read(ref _value);

        public void Report(RecorderStatus value) => Volatile.Write(ref _value, value);
    }

    public static async Task<int> RunAsync(int? seconds, string? historyPath, CancellationToken cancellationToken)
    {
        if (seconds is <= 0)
        {
            await Console.Error.WriteLineAsync("--seconds must be at least 1.");
            return 2;
        }

        if (PlatformServices.Current.CreateMetricSource() is not { } probe)
        {
            await Console.Error.WriteLineAsync("Live recording isn't supported on this system.");
            return 1;
        }

        probe.Dispose();
        var path = historyPath ?? HistoryStore.DefaultPath;
        var status = new LatestStatus();
        using var recorder = new Recorder(
            path, () => PlatformServices.Current.CreateMetricSource()!, status, createProcessSource: PlatformServices.Current.CreateProcessSource);

        Console.WriteLine($"Recording to {Path.GetFullPath(path)}. "
            + (seconds is null ? "Press Ctrl+C to stop." : $"Stops after {seconds} s, or on Ctrl+C."));
        recorder.Start();
        try
        {
            var stopAt = seconds is { } s ? DateTimeOffset.Now.AddSeconds(s) : DateTimeOffset.MaxValue;
            while (recorder.IsRecording && DateTimeOffset.Now < stopAt)
            {
                await Task.Delay(250, cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            // Ctrl+C: stop normally and keep what was recorded.
        }

        try
        {
            await recorder.StopAsync();
        }
#pragma warning disable CA1031 // The command's boundary: say why recording failed instead of printing a stack trace.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            await Console.Error.WriteLineAsync($"Recording failed: {ex.Message}");
            return 1;
        }

        if (status.Value is not { } final)
        {
            await Console.Error.WriteLineAsync("Recording ended before the first sample.");
            return 1;
        }

        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Recorded {final.SampleCount} samples, {final.VerifiedSaved} confirmed on disk."));
        if (final.Error is { } error)
        {
            await Console.Error.WriteLineAsync($"Recording stopped early: {error}");
            return 1;
        }

        return 0;
    }
}
