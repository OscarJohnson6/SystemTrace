using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;

namespace SystemTrace.Storage;

/// <summary>
/// Recording samples as compressed JSON. Recordings are kept until the user deletes them, and this takes under a third
/// of the space. Rows from before 1.4.2 hold plain text, which SQLite tells apart by the value's type.
/// </summary>
internal static class PackedJson
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { Converters = { new RoundedDouble() } };

    public static byte[] Pack<T>(T value)
    {
        using var buffer = new MemoryStream();
        using (var deflate = new DeflateStream(buffer, CompressionLevel.Optimal))
        {
            JsonSerializer.Serialize(deflate, value, Options);
        }

        return buffer.ToArray();
    }

    public static T? Read<T>(SqliteDataReader reader, int column)
    {
        if (reader.GetFieldType(column) == typeof(string))
        {
            return JsonSerializer.Deserialize<T>(reader.GetString(column), Options);
        }

        using var deflate = new DeflateStream(new MemoryStream(reader.GetFieldValue<byte[]>(column)), CompressionMode.Decompress);
        return JsonSerializer.Deserialize<T>(deflate, Options);
    }

    // Counters come with 15 digits, of which three decimals (a microsecond, a thousandth of a percent) already exceed their accuracy.
    private sealed class RoundedDouble : JsonConverter<double>
    {
        public override double Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.GetDouble();

        public override void Write(Utf8JsonWriter writer, double value, JsonSerializerOptions options) => writer.WriteNumberValue(Math.Round(value, 3));
    }
}
