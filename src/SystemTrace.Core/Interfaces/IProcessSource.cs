using SystemTrace.Core.Models;

namespace SystemTrace.Core.Interfaces;

/// <summary>Reads how much each running program uses right now. One implementation per platform.</summary>
public interface IProcessSource : IDisposable
{
    /// <summary>
    /// Every program's usage since the previous call; null on the first call, since CPU and disk rates need two
    /// readings to compare.
    /// </summary>
    IReadOnlyList<ProcessUsage>? Sample();
}
