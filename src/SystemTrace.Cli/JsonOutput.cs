using System.Text.Encodings.Web;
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
        // The default encoder escapes characters like < > & ' as < etc. for safe embedding in
        // HTML. Reports are standalone files meant to be read, so keep log messages legible.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static void Write<T>(TextWriter writer, T value) =>
        writer.WriteLine(Serialize(value));

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);
}
