using System.Text.RegularExpressions;

namespace SystemTrace.Core.Reporting;

/// <summary>
/// Hides personal details in a finished JSON export: the one list of what counts as personal, used by every export.
/// Working on the text rather than the model catches every place a detail can appear, including inside log messages
/// and paths. To hide a new kind of detail, add a rule to <see cref="Rules"/>.
/// </summary>
/// <remarks>
/// Two ways to find them: names, which only the caller knows, and rules for things with a recognizable shape. IP
/// addresses are deliberately not a rule: they look exactly like version numbers (10.0.26.100), which exports are full of.
/// Hardware models are kept, because without them a report can't be used to diagnose anything.
/// </remarks>
public static class ReportRedactor
{
    public const string Placeholder = "[redacted]";

    /// <summary>What was hidden, in words for the user.</summary>
    public const string Hidden = "Machine and user names, account IDs, email and MAC addresses and serial numbers";

    // Shorter names would match inside ordinary words and corrupt the report.
    private const int MinimumLength = 3;

    // In JSON a line break before a word is written \n, so in \nOscar the "n" isn't part of the name. An even number of
    // backslashes is a literal backslash instead, as in the path \\nOscar.
    private const string UnpairedBackslash = @"(?<!\\)(?:\\\\)*\\";
    private const string AfterEscape = $"(?<={UnpairedBackslash}[bfnrt])";
    private const string NotInsideEscape = $"(?<!{UnpairedBackslash})";

    private static readonly (Regex Pattern, string Replacement)[] Rules =
    [
        // The folder name in C:\Users\name or /home/name: other people's accounts, and short forms such as JOHNSM~1.
        (Rule("""(?<before>(?:\\\\|/)Users(?:\\\\|/)|/home/)(?!(?:Public|Default|Default User|All Users)(?:\\|/|"))(?:[^\\/"<>|:*?]+(?=\\\\|/)|[^\\/"\s]+)"""), $"${{before}}{Placeholder}"),
        // Windows account IDs. Well-known ones, such as S-1-5-18 for the system itself, identify nobody and are kept.
        (Rule(Start("A-Za-z0-9-") + @"S-1-(?:5-21|12-1)(?:-\d+){3,}"), Placeholder),
        (Rule(Start("A-Za-z0-9._%+-") + @"[A-Za-z0-9._%+-]+@[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)*\.[A-Za-z]{2,}"), Placeholder),
        // Network cards' hardware addresses.
        (Rule(Start("0-9A-Za-z:-") + "[0-9A-F]{2}(?:[:-][0-9A-F]{2}){5}(?![:-]?[0-9A-Z])"), Placeholder),
        // Any field named like a serial number. All zeros means the hardware reports none, which is worth keeping.
        (Rule("""(?<before>"\w*serial\w*"\s*:\s*")(?!(?:0x)?0+")(?:[^"\\]|\\.)+(?=")"""), $"${{before}}{Placeholder}"),
    ];

    /// <param name="json">The finished JSON text; it stays valid JSON.</param>
    /// <param name="names">Machine and user names to hide wherever they appear as whole words.</param>
    public static string Redact(string json, IEnumerable<string?> names)
    {
        // Longest first, so "Oscar-PC" is replaced whole before "Oscar" can match inside it.
        var ordered = names
            .Where(n => n is { Length: >= MinimumLength })
            .Select(n => n!.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(n => n.Length);
        foreach (var name in ordered)
        {
            json = Regex.Replace(
                json,
                Start("A-Za-z0-9") + Regex.Escape(name) + "(?![A-Za-z0-9])",
                Placeholder,
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        foreach (var (pattern, replacement) in Rules)
        {
            json = pattern.Replace(json, replacement);
        }

        return json;
    }

    // The start of a whole word: not after one of these characters, unless that character belongs to an escape.
    private static string Start(string wordCharacters) => $"{NotInsideEscape}(?:(?<![{wordCharacters}])|{AfterEscape})";

    private static Regex Rule(string pattern) => new(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
}
