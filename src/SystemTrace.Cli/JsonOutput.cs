using SystemTrace.Services;

namespace SystemTrace.Cli;

/// <summary>--json output, in the same format as exported reports.</summary>
internal static class JsonOutput
{
    public static void Write<T>(TextWriter writer, T value) =>
        writer.WriteLine(Serialize(value));

    public static string Serialize<T>(T value) => ReportExporter.Serialize(value);
}
