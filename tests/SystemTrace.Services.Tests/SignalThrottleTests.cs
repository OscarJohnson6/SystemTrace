namespace SystemTrace.Services.Tests;

public class SignalThrottleTests
{
    [Fact]
    public async Task AFloodOfSignalsBecomesFewCallsAndTheLastIsNotLost()
    {
        var calls = 0;
        var signalled = 0;
        var seen = 0;
        using var throttle = new SignalThrottle(
            () =>
            {
                calls++;
                seen = Volatile.Read(ref signalled);
                return Task.CompletedTask;
            },
            settle: TimeSpan.FromMilliseconds(20),
            minimumGap: TimeSpan.FromMilliseconds(300));

        for (var i = 0; i < 100; i++)
        {
            Interlocked.Increment(ref signalled);
            throttle.Signal();
            await Task.Delay(2);
        }

        await Task.Delay(1500);
        Assert.InRange(calls, 1, 12);
        Assert.Equal(100, seen);
    }

    [Fact]
    public async Task NothingRunsAfterDispose()
    {
        var calls = 0;
        var throttle = new SignalThrottle(() => { calls++; return Task.CompletedTask; }, TimeSpan.FromMilliseconds(100), TimeSpan.Zero);
        throttle.Signal();
        throttle.Dispose();
        throttle.Signal();
        await Task.Delay(300);
        Assert.Equal(0, calls);
    }
}
