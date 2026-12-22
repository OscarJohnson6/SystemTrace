namespace SystemTrace.Services.Tests;

public class DeepScanTests
{
    [Fact]
    public async Task DumpFailureIsReportedInsteadOfFailingTheScan()
    {
        var run = await DeepScan.DumpsOrProblemAsync(() => throw new InvalidOperationException("no debugger"));

        Assert.Equal("The analysis failed: no debugger", run?.Problem);
    }

    [Fact]
    public async Task CancellingStillStopsTheScan() =>
        await Assert.ThrowsAsync<OperationCanceledException>(
            () => DeepScan.DumpsOrProblemAsync(() => throw new OperationCanceledException()));
}
