using SystemTrace.Core.Models;

namespace SystemTrace.Core.Analysis;

/// <param name="Min">In display units (e.g. GiB, not bytes); see <see cref="Display"/>.</param>
/// <param name="TimeAtOrAboveHigh">How long a percentage stayed at or above <see cref="RecordingAnalysis.HighThreshold"/>; zero for other units.</param>
public sealed record MetricSummary(
    string Metric,
    MetricDisplay Display,
    double Min,
    double Average,
    double Max,
    DateTimeOffset MaxAt,
    double Last,
    TimeSpan TimeAtOrAboveHigh);

/// <summary>Statistics and chart data for recorded samples. Pure functions, so they can be tested with made-up samples.</summary>
public static class RecordingAnalysis
{
    /// <summary>"Sustained high" means at or above this percentage.</summary>
    public const double HighThreshold = 90;

    public static IReadOnlyList<MetricSummary> Summarize(IReadOnlyList<MetricSample> samples, TimeSpan interval)
    {
        return samples
            .SelectMany(s => s.Values.Select(v => (s.Timestamp, Metric: v.Key, v.Value)))
            .GroupBy(x => x.Metric, StringComparer.Ordinal)
            .Select(g =>
            {
                var display = MetricNames.Describe(g.Key);
                var values = g.Select(x => (x.Timestamp, Value: x.Value / display.Divisor)).ToList();
                var peak = values.MaxBy(x => x.Value);
                var high = display.IsPercent ? interval * values.Count(x => x.Value >= HighThreshold) : TimeSpan.Zero;
                return new MetricSummary(
                    g.Key, display, values.Min(x => x.Value), values.Average(x => x.Value), peak.Value, peak.Timestamp, values[^1].Value, high);
            })
            .OrderBy(s => s.Display.Order)
            .ThenBy(s => s.Metric, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>One metric over time in display units, with NaN where a sample lacks it (so a chart can leave a gap).</summary>
    public static IReadOnlyList<double> Series(IReadOnlyList<MetricSample> samples, string metric)
    {
        var divisor = MetricNames.Describe(metric).Divisor;
        return samples.Select(s => s.Values.TryGetValue(metric, out var value) ? value / divisor : double.NaN).ToList();
    }

    /// <summary>
    /// Reduces a series to at most <paramref name="maxPoints"/> values for drawing. Each point keeps the
    /// highest value in its group, so a one-second spike survives even when thousands of seconds share a pixel.
    /// </summary>
    public static IReadOnlyList<double> Downsample(IReadOnlyList<double> values, int maxPoints)
    {
        if (values.Count <= maxPoints)
        {
            return values;
        }

        var result = new double[maxPoints];
        for (var i = 0; i < maxPoints; i++)
        {
            var start = (int)((long)i * values.Count / maxPoints);
            var end = (int)((long)(i + 1) * values.Count / maxPoints);
            var max = double.NaN;
            for (var j = start; j < end; j++)
            {
                if (!double.IsNaN(values[j]) && (double.IsNaN(max) || values[j] > max))
                {
                    max = values[j];
                }
            }

            result[i] = max;
        }

        return result;
    }
}

/// <param name="LastSampleAt">The last recorded moment before the crash: as close to the crash as the recording got.</param>
/// <param name="GapBeforeDetection">From the last sample until Windows recorded the incident after restarting.</param>
/// <param name="EndedUnexpectedly">The recording never stopped cleanly, which is what a crash or power loss does to it.</param>
public sealed record CrashRecording(
    DateTimeOffset LastSampleAt,
    TimeSpan GapBeforeDetection,
    bool EndedUnexpectedly,
    IReadOnlyList<MetricSample> Samples);

/// <summary>Finds what was recorded just before a crash.</summary>
public static class CrashContext
{
    /// <summary>How much recording before the crash to show.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(5);

    /// <summary>
    /// The longest plausible time between the crash and Windows recording it at the next boot. A recording
    /// that ended earlier than this before the incident is unrelated to it.
    /// </summary>
    public static readonly TimeSpan MaxGap = TimeSpan.FromMinutes(60);

    /// <summary>The sample range to load for an incident detected at <paramref name="detectedAt"/>.</summary>
    public static (DateTimeOffset From, DateTimeOffset To) QueryRange(DateTimeOffset detectedAt) =>
        (detectedAt - MaxGap - Window, detectedAt);

    /// <param name="samples">Samples from <see cref="QueryRange"/>.</param>
    /// <param name="sessions">Recording sessions, to tell a crash-ended recording from one stopped normally.</param>
    public static CrashRecording? Find(DateTimeOffset detectedAt, IReadOnlyList<MetricSample> samples, IReadOnlyList<RecordingSession> sessions)
    {
        var before = samples.Where(s => s.Timestamp <= detectedAt).OrderBy(s => s.Timestamp).ToList();
        if (before.Count == 0)
        {
            return null;
        }

        var last = before[^1].Timestamp;
        if (detectedAt - last > MaxGap)
        {
            return null;
        }

        var session = sessions.LastOrDefault(s => s.StartedAt <= last);
        var endedUnexpectedly = session is not null && (session.StoppedAt is null || session.StoppedAt > detectedAt);

        return new CrashRecording(last, detectedAt - last, endedUnexpectedly, before.Where(s => s.Timestamp >= last - Window).ToList());
    }
}
