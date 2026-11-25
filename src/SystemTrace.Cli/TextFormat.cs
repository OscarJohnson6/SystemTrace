using System.Globalization;

namespace SystemTrace.Cli;

/// <summary>Shared formatting for human-readable output. Null always prints as "Unavailable".</summary>
internal static class TextFormat
{
    public const string Unavailable = "Unavailable";

    public static void Field(TextWriter writer, string label, string? value) =>
        writer.WriteLine($"{label + ":",-14}{value ?? Unavailable}");

    public static string? Bytes(ulong? bytes) =>
        bytes is null ? null : string.Create(CultureInfo.InvariantCulture, $"{bytes.Value / (1024.0 * 1024 * 1024):F1} GiB");

    public static string Date(DateTimeOffset value) =>
        value.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static string DateTime(DateTimeOffset value) =>
        value.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    public static string Date(DateOnly value) => value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static string Truncate(string text, int length) =>
        text.Length <= length ? text : string.Concat(text.AsSpan(0, length - 3), "...");

    /// <summary>"Microsoft-Windows-Kernel-Power" reads better as "Kernel-Power" in a table.</summary>
    public static string ShortProvider(string provider) =>
        provider.StartsWith("Microsoft-Windows-", StringComparison.Ordinal) ? provider["Microsoft-Windows-".Length..] : provider;
}
