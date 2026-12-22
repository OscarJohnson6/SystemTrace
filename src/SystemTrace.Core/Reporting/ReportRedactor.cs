using System.Text.RegularExpressions;

namespace SystemTrace.Core.Reporting;

/// <summary>
/// Replaces identifying names (machine name, user name) in finished report text. Working on
/// the text rather than the model catches every place a name can appear, including inside log
/// messages and file paths such as C:\Users\name\....
/// </summary>
public static class ReportRedactor
{
    public const string Placeholder = "[redacted]";

    // Shorter names would match inside ordinary words and corrupt the report.
    private const int MinimumLength = 3;

    public static string Redact(string text, IEnumerable<string?> identifiers)
    {
        // Longest first, so "Oscar-PC" is replaced whole before "Oscar" can match inside it.
        var names = identifiers
            .Where(n => n is { Length: >= MinimumLength })
            .Select(n => n!.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(n => n.Length);

        foreach (var name in names)
        {
            // Whole names only: a letter or digit on either side means it is part of another word. The exception is
            // the letter of a JSON escape: a name after a line break is written \nOscar. An even number of
            // backslashes before the n is a literal backslash instead, as in the path \\nOscar.
            var pattern = $@"(?:(?<![A-Za-z0-9])|(?<=(?<!\\)(?:\\\\)*\\[bfnrt])){Regex.Escape(name)}(?![A-Za-z0-9])";
            text = Regex.Replace(text, pattern, Placeholder, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        return text;
    }
}
