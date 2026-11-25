namespace SystemTrace.Core.Interfaces;

/// <summary>Reads the current hardware load. One implementation per platform.</summary>
public interface IMetricSource : IDisposable
{
    /// <summary>
    /// Reads every available metric now, keyed by <see cref="Models.MetricNames"/>. Rate metrics
    /// (CPU %, disk %) compare against the previous call, so the first call may return fewer values.
    /// </summary>
    IReadOnlyDictionary<string, double> Sample();
}
