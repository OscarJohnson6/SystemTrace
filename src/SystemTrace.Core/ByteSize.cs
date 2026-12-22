using System.Globalization;

namespace SystemTrace.Core;

/// <summary>File and memory sizes for people, in the units Windows shows: "34.2 MB".</summary>
public static class ByteSize
{
    private const double KB = 1024;
    private const double MB = KB * 1024;
    private const double GB = MB * 1024;

    public static string Text(long bytes) => bytes switch
    {
        >= (long)GB => string.Create(CultureInfo.InvariantCulture, $"{bytes / GB:0.0} GB"),
        >= (long)MB => string.Create(CultureInfo.InvariantCulture, $"{bytes / MB:0.0} MB"),
        _ => string.Create(CultureInfo.InvariantCulture, $"{bytes / KB:0} KB"),
    };
}
