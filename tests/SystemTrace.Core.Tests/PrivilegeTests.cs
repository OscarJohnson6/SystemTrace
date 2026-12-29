using System.Text.RegularExpressions;

namespace SystemTrace.Core.Tests;

/// <summary>
/// The app's privileges, checked against its source code: which files may ask for administrator rights, start programs,
/// use the network or change the registry. Adding one elsewhere fails here, so it's a decision instead of an accident.
/// </summary>
public class PrivilegeTests
{
    [Theory]
    // Reading crash dumps is the only thing done as administrator.
    [InlineData("administrator rights", @"""runas""|requireAdministrator|highestAvailable", "DumpCopier.cs")]
    // The dump helper, Microsoft's debugger, and winget in a window the user sees.
    [InlineData("starting programs", @"Process\.Start\(|new ProcessStartInfo", "DebuggerInstaller.cs", "DumpCopier.cs", "LinuxEventLogProvider.cs", "WindowsDebugger.cs")]
    // Microsoft's symbol server, through the debugger. SystemTrace itself opens no connection and listens on no port.
    [InlineData("using the network", @"HttpClient|WebRequest|WebClient|TcpClient|TcpListener|HttpListener|UdpClient|new Socket\(|https?://(?!learn\.microsoft\.com|www\.sqlite\.org|github\.com|schemas\.|www\.w3\.org)[\w.]+/", "WindowsDebugger.cs")]
    [InlineData("changing the registry", @"CreateSubKey|DeleteSubKey|DeleteValue\(|writable:\s*true|RegistryKeyPermissionCheck")]
    public void OnlyTheseFilesAreAllowed(string what, string pattern, params string[] allowed)
    {
        var source = new DirectoryInfo(Path.Combine(RepositoryRoot(), "src"));
        var separator = Path.DirectorySeparatorChar;
        var files = source.EnumerateFiles("*", SearchOption.AllDirectories)
            .Where(f => f.Extension is ".cs" or ".manifest" or ".csproj")
            .Where(f => !f.FullName.Contains($"{separator}obj{separator}", StringComparison.Ordinal)
                && !f.FullName.Contains($"{separator}bin{separator}", StringComparison.Ordinal))
            .ToList();
        Assert.True(files.Count > 50, "The source code wasn't found, so nothing was checked.");

        var found = files.Where(f => Regex.IsMatch(File.ReadAllText(f.FullName), pattern)).Select(f => f.Name).Order(StringComparer.Ordinal);

        Assert.True(allowed.SequenceEqual(found), $"Files {what}: {string.Join(", ", found)}. Allowed: {string.Join(", ", allowed)}.");
    }

    private static string RepositoryRoot()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "SystemTrace.slnx")))
        {
            folder = folder.Parent;
        }

        return folder?.FullName ?? throw new InvalidOperationException("The repository folder wasn't found.");
    }
}
