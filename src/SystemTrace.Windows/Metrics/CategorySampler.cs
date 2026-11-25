using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.Versioning;

namespace SystemTrace.Windows.Metrics;

/// <summary>
/// Reads every counter and instance of one performance counter category in a single call, and turns
/// two consecutive readings into values. Rate counters (CPU %, disk %) are only meaningful as the
/// change between two readings, which is why the first call returns nothing.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class CategorySampler(string categoryName)
{
    private InstanceDataCollectionCollection? _previous;
    private bool _unavailable;

    /// <returns>Counter name → instance name → value; null on the first call or if the category doesn't exist here.</returns>
    public Dictionary<string, Dictionary<string, double>>? Sample()
    {
        if (_unavailable)
        {
            return null;
        }

        InstanceDataCollectionCollection current;
        try
        {
            current = new PerformanceCounterCategory(categoryName).ReadCategory();
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or UnauthorizedAccessException)
        {
            // E.g. no "GPU Engine" category on a system without a WDDM 2.x driver. Its metrics are simply absent.
            _unavailable = true;
            return null;
        }

        var previous = _previous;
        _previous = current;
        if (previous is null)
        {
            return null;
        }

        var result = new Dictionary<string, Dictionary<string, double>>(StringComparer.Ordinal);
        foreach (InstanceDataCollection counter in current.Values)
        {
            if (previous[counter.CounterName] is not { } before)
            {
                continue;
            }

            var values = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (InstanceData instance in counter.Values)
            {
                // Instances come and go between readings (a process starts using the GPU); skip those without a pair.
                if (before.Contains(instance.InstanceName))
                {
                    values[instance.InstanceName] = CounterSample.Calculate(before[instance.InstanceName].Sample, instance.Sample);
                }
            }

            result[counter.CounterName] = values;
        }

        return result;
    }
}
