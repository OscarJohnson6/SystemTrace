using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace SystemTrace.Core.Reporting;

/// <summary>
/// Lays out JSON for reading: anything short enough goes on one line, the rest is indented. Usual indentation gives every
/// field its own line, which made a third of a report whitespace and a single driver ten lines. The values don't change.
/// </summary>
public static class JsonLayout
{
    private const int MaxLine = 400;

    private static readonly JsonWriterOptions Inline = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static string Format(string json)
    {
        using var document = JsonDocument.Parse(json);
        var output = new StringBuilder(json.Length);
        Write(document.RootElement, 0, output);
        return output.ToString();
    }

    private static void Write(JsonElement element, int depth, StringBuilder output)
    {
        var isObject = element.ValueKind == JsonValueKind.Object;
        if (!isObject && element.ValueKind != JsonValueKind.Array)
        {
            output.Append(Compact(element));
            return;
        }

        // The outermost level is always spread out, so even a small file has one section per line.
        if (depth > 0 && Compact(element) is { Length: <= MaxLine } line)
        {
            output.Append(line);
            return;
        }

        output.Append(isObject ? '{' : '[');
        var first = true;
        if (isObject)
        {
            foreach (var property in element.EnumerateObject())
            {
                NextLine(ref first);
                output.Append('"').Append(JavaScriptEncoder.UnsafeRelaxedJsonEscaping.Encode(property.Name)).Append("\": ");
                Write(property.Value, depth + 1, output);
            }
        }
        else
        {
            foreach (var item in element.EnumerateArray())
            {
                NextLine(ref first);
                Write(item, depth + 1, output);
            }
        }

        if (!first)
        {
            output.Append('\n').Append(' ', depth);
        }

        output.Append(isObject ? '}' : ']');

        void NextLine(ref bool isFirst)
        {
            output.Append(isFirst ? "\n" : ",\n").Append(' ', depth + 1);
            isFirst = false;
        }
    }

    private static string Compact(JsonElement element)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, Inline))
        {
            element.WriteTo(writer);
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }
}
