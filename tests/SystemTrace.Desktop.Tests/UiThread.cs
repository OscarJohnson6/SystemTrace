using System.Collections.Concurrent;
using System.Diagnostics;

namespace SystemTrace.Desktop.Tests;

/// <summary>
/// Stands in for the window's thread: everything awaited in a test continues on this one thread, as in the app. Without
/// it, the recorder's reports would arrive on several threads at once, which never happens in the real window.
/// </summary>
internal sealed class UiThread : SynchronizationContext
{
    private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = [];

    public override void Post(SendOrPostCallback d, object? state) => _queue.Add((d, state));

    public static Task RunAsync(Func<Task> test) => Task.Factory.StartNew(
        () =>
        {
            var thread = new UiThread();
            SetSynchronizationContext(thread);
            var running = test();
            while (!running.IsCompleted)
            {
                if (thread._queue.TryTake(out var work, millisecondsTimeout: 10))
                {
                    work.Callback(work.State);
                }
            }

            running.GetAwaiter().GetResult();
        },
        CancellationToken.None,
        TaskCreationOptions.LongRunning,
        TaskScheduler.Default);

    /// <summary>Waits for the thing itself instead of a fixed time: a build machine can be many times slower than a PC.</summary>
    public static async Task UntilAsync(Func<bool> condition, string what)
    {
        var waited = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(waited.Elapsed < TimeSpan.FromSeconds(20), $"Never happened: {what}.");
            await Task.Delay(20);
        }
    }
}
