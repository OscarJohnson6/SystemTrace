using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.Versioning;

namespace SystemTrace.Windows.Metrics;

/// <summary>
/// Reads every counter and instance of one performance counter category in a single call, and turns
/// two consecutive readings into values. Rate counters (CPU %, disk %) are only meaningful as the
/// change between two readings, which is why the first call returns nothing.
/// </summary>
/// <param name="categoryName">The category's English name.</param>
/// <param name="instancesAreProcesses">
/// For "Process": pair instances by process, not by name. Windows calls same-named processes "x", "x#1", "x#2" and
/// renames the rest when one exits, so by name one process's lifetime total is subtracted from another's. An idle
/// program then shows a huge burst of CPU and disk use that never happened.
/// </param>
[SupportedOSPlatform("windows")]
internal sealed class CategorySampler(string categoryName, bool instancesAreProcesses = false)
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

        var sameProcess = instancesAreProcesses ? CounterMath.PairProcesses(Processes(previous), Processes(current)) : null;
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
                var nameBefore = sameProcess is null ? instance.InstanceName : sameProcess.GetValueOrDefault(instance.InstanceName);
                if (nameBefore is not null && before.Contains(nameBefore))
                {
                    values[instance.InstanceName] = CounterSample.Calculate(before[nameBefore].Sample, instance.Sample);
                }
            }

            result[counter.CounterName] = values;
        }

        return result;
    }

    /// <summary>Instance name → which process it is. The raw value of "Elapsed Time" is the moment the process started.</summary>
    private static Dictionary<string, (long Id, long Started)> Processes(InstanceDataCollectionCollection reading)
    {
        var result = new Dictionary<string, (long Id, long Started)>(StringComparer.Ordinal);
        if (reading["ID Process"] is { } ids && reading["Elapsed Time"] is { } started)
        {
            foreach (InstanceData id in ids.Values)
            {
                if (started[id.InstanceName] is { } start)
                {
                    result[id.InstanceName] = (id.RawValue, start.RawValue);
                }
            }
        }

        return result;
    }
}
