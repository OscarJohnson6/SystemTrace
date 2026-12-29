namespace SystemTrace.Services;

/// <summary>
/// Turns any number of signals into a few calls. A failing device can log hundreds of errors a minute, and each refresh
/// reads the history again, so signals are gathered for a moment and calls keep a minimum distance.
/// </summary>
public sealed class SignalThrottle(Func<Task> action, TimeSpan settle, TimeSpan minimumGap) : IDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _running = new(1, 1);
    private int _pending;
    private long _lastRun = long.MinValue;

    /// <summary>Safe from any thread. Signals while a call is waiting join it; one during a call leads to another call.</summary>
    public void Signal()
    {
        if (!_stop.IsCancellationRequested && Interlocked.Exchange(ref _pending, 1) == 0)
        {
            _ = RunAsync();
        }
    }

    public void Dispose() => _stop.Cancel();

    private async Task RunAsync()
    {
        try
        {
            await Task.Delay(settle, _stop.Token).ConfigureAwait(false);
            await _running.WaitAsync(_stop.Token).ConfigureAwait(false);
            try
            {
                if (_lastRun != long.MinValue && minimumGap - TimeSpan.FromMilliseconds(Environment.TickCount64 - _lastRun) is { Ticks: > 0 } wait)
                {
                    await Task.Delay(wait, _stop.Token).ConfigureAwait(false);
                }

                Interlocked.Exchange(ref _pending, 0);
                await action().ConfigureAwait(false);
            }
            finally
            {
                _lastRun = Environment.TickCount64;
                _running.Release();
            }
        }
        catch (OperationCanceledException)
        {
            // Turned off, or the app is closing.
        }
    }
}
