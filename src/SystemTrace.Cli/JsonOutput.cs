using System.Text.Json;
using System.Text.Json.Serialization;

namespace SystemTrace.Cli;

internal static class JsonOutput
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        // Enums as names ("KernelCrash"), so exports stay readable and stable if enum order changes.
        Converters = { new JsonStringEnumConverter() },
    };

    public static void Write<T>(TextWriter writer, T value) =>
        writer.WriteLine(JsonSerializer.Serialize(value, Options));
}
