using System.Text.RegularExpressions;

namespace SystemTrace.Core.Tests;

/// <summary>
/// Windows and Linux code stay apart: only PlatformServices asks which system this is, and the window, the command line and
/// the shared code use what IPlatform offers. Checked against the source, so a shortcut fails here instead of on the other system.
/// </summary>
public class SystemSeparationTests
{
    [Theory]
    [InlineData("shared code", new[] { "Core", "Storage", "Services", "Cli", "Desktop" },
        @"OperatingSystem\.Is[A-Z]|IsOSPlatform|SupportedOSPlatform\(|SystemTrace\.(Windows|Linux)\b", "PlatformServices.cs", "SystemTrace.Services.csproj")]
    [InlineData("Windows code using Linux code", new[] { "Windows" }, @"SystemTrace\.Linux\b")]
    [InlineData("Linux code using Windows code", new[] { "Linux" }, @"SystemTrace\.Windows\b")]
    public void OnlyTheseFilesKnowTheSystem(string what, string[] projects, string pattern, params string[] allowed)
    {
        var separator = Path.DirectorySeparatorChar;
        var files = projects
            .SelectMany(p => new DirectoryInfo(Path.Combine(Source(), $"SystemTrace.{p}")).EnumerateFiles("*", SearchOption.AllDirectories))
            .Where(f => f.Extension is ".cs" or ".axaml" or ".csproj")
            .Where(f => !f.FullName.Contains($"{separator}obj{separator}", StringComparison.Ordinal)
                && !f.FullName.Contains($"{separator}bin{separator}", StringComparison.Ordinal))
            .ToList();
        Assert.True(files.Count > 5, "The source code wasn't found, so nothing was checked.");

        var found = files.Where(f => Regex.IsMatch(File.ReadAllText(f.FullName), pattern)).Select(f => f.Name).Order(StringComparer.Ordinal).ToList();

        Assert.True(allowed.SequenceEqual(found), $"{what}: {string.Join(", ", found)}. Allowed: {string.Join(", ", allowed)}.");
    }

    private static string Source()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "SystemTrace.slnx")))
        {
            folder = folder.Parent;
        }

        return Path.Combine(folder?.FullName ?? throw new InvalidOperationException("The repository folder wasn't found."), "src");
    }
}
