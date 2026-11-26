using System.Buffers;
using SystemTrace.Core.Models;

namespace SystemTrace.Core.Analysis;

/// <summary>
/// Pulls the key fields out of the text the Windows debugger prints for "!analyze -v". The output is meant for
/// people, but its summary lines have a stable "NAME:  value" form that Microsoft's own crash tooling relies on.
/// </summary>
public static class DebuggerOutputParser
{
    private const int MaxStackFrames = 24;

    private static readonly SearchValues<char> FieldNameCharacters = SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_");

    /// <returns>Null if the text holds no analysis at all (the debugger failed before analyzing).</returns>
    public static DebuggerFindings? Parse(string output)
    {
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        var stack = new List<string>();
        var inStack = false;

        foreach (var raw in output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (inStack)
            {
                if (line.Trim().Length == 0)
                {
                    inStack = false;
                }
                else if (stack.Count < MaxStackFrames && StackFrame(line) is { } frame)
                {
                    stack.Add(frame);
                }

                continue;
            }

            if (line.StartsWith("STACK_TEXT:", StringComparison.Ordinal))
            {
                inStack = true;
                continue;
            }

            // "MODULE_NAME: nt", "IMAGE_NAME:  ntkrnlmp.exe": an upper-case name at the start of the line.
            var colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon > 0 && line[0] is >= 'A' and <= 'Z' && line.AsSpan(0, colon).IndexOfAnyExcept(FieldNameCharacters) < 0)
            {
                var value = line[(colon + 1)..].Trim();
                if (value.Length > 0)
                {
                    fields.TryAdd(line[..colon], value);
                }
            }
        }

        if (fields.Count == 0 && stack.Count == 0)
        {
            return null;
        }

        string? Field(string name) => fields.GetValueOrDefault(name);
        var symbolsMissing = output.Contains("Kernel symbols are WRONG", StringComparison.Ordinal)
            || output.Contains("Symbol file could not be found", StringComparison.Ordinal)
            || output.Contains("Your debugger is not using the correct symbols", StringComparison.Ordinal);

        return new DebuggerFindings(
            Field("MODULE_NAME"),
            Field("IMAGE_NAME"),
            Field("IMAGE_VERSION"),
            Field("SYMBOL_NAME"),
            Field("PROCESS_NAME"),
            Field("FAILURE_BUCKET_ID"),
            stack,
            symbolsMissing);
    }

    // "ffffa08f`2b4c6f08 fffff806`3d6a9b29     : 00000000`0000001a ... : nt!KeBugCheckEx": the function is after the last " : ".
    private static string? StackFrame(string line)
    {
        var separator = line.LastIndexOf(" : ", StringComparison.Ordinal);
        var frame = (separator >= 0 ? line[(separator + 3)..] : line).Trim();
        return frame.Length == 0 ? null : frame;
    }
}
