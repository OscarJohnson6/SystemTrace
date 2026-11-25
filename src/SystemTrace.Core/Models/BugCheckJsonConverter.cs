using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SystemTrace.Core.Models;

/// <summary>
/// Writes stop codes the way Windows and debuggers show them, as hex strings:
/// {"code":"0x1A","name":"MEMORY_MANAGEMENT","signature":"0x1A/0x41792","parameters":["0x41792", ...]}.
/// Numbers would be wrong as well as unfamiliar: 64-bit parameters exceed the 2^53 integers
/// that JavaScript and many other JSON readers represent exactly, so they would be silently rounded.
/// </summary>
public sealed class BugCheckJsonConverter : JsonConverter<BugCheck>
{
    public override void Write(Utf8JsonWriter writer, BugCheck value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WriteString("code", Hex(value.Code));
        writer.WriteString("name", value.Name);
        writer.WriteString("signature", value.Signature);
        writer.WriteStartArray("parameters");
        foreach (var parameter in new[] { value.Parameter1, value.Parameter2, value.Parameter3, value.Parameter4 })
        {
            writer.WriteStringValue(Hex(parameter));
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    public override BugCheck Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var document = JsonDocument.ParseValue(ref reader);
        var root = document.RootElement;
        var parameters = root.GetProperty("parameters").EnumerateArray().Select(p => ParseHex(p.GetString())).ToArray();
        if (parameters.Length != 4)
        {
            throw new JsonException("A bugcheck must have exactly four parameters.");
        }

        return new BugCheck((uint)ParseHex(root.GetProperty("code").GetString()), parameters[0], parameters[1], parameters[2], parameters[3]);
    }

    private static string Hex(ulong value) => string.Create(CultureInfo.InvariantCulture, $"0x{value:X}");

    private static ulong ParseHex(string? text) =>
        text is not null
        && text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
        && ulong.TryParse(text.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value)
            ? value
            : throw new JsonException($"Expected a 0x-prefixed hex value, got '{text}'.");
}
