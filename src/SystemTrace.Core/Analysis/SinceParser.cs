using System.Globalization;

namespace SystemTrace.Core.Analysis;

/// <summary>
/// Parses a time-window argument shared by the CLI and (later) the GUI: a relative span
/// ("90m", "24h", "7d"), a local date ("2026-10-01"), or "all" for all available history.
/// </summary>
public static class SinceParser
{
    public const string Default = "7d";

    /// <param name="now">Injected so results are testable; callers pass DateTimeOffset.Now.</param>
    /// <param name="since">The window start, or null for "all".</param>
    public static bool TryParse(string? text, DateTimeOffset now, out DateTimeOffset? since)
    {
        since = null;
        var value = text?.Trim();
        if (string.IsNullOrEmpty(value))
        {
            return false;
        }

        if (string.Equals(value, "all", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            // Midnight in the caller's time zone, which is how a person means "since October 1".
            since = new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue), now.Offset);
            return true;
        }

        if (value.Length >= 2
            && int.TryParse(value[..^1], NumberStyles.None, CultureInfo.InvariantCulture, out var amount)
            && amount > 0)
        {
            TimeSpan? span = char.ToLowerInvariant(value[^1]) switch
            {
                'm' => TimeSpan.FromMinutes(amount),
                'h' => TimeSpan.FromHours(amount),
                'd' => TimeSpan.FromDays(amount),
                _ => null,
            };

            if (span is not null)
            {
                since = now - span.Value;
                return true;
            }
        }

        return false;
    }
}
