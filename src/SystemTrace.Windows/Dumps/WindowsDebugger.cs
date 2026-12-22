using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32;

namespace SystemTrace.Windows.Dumps;

/// <summary>A runnable console debugger (cdb.exe) and where it came from.</summary>
/// <param name="Source">E.g. "WinDbg 1.2611.4001.0 (copied engine)" or "Windows SDK Debugging Tools".</param>
public sealed record DebuggerLocation(string CdbPath, string Source, string Version);

/// <summary>What could be used to analyze dumps on this PC.</summary>
/// <param name="Ready">A debugger that can run now.</param>
/// <param name="WinDbgPackageFolder">An installed WinDbg (Microsoft Store / winget) whose engine could be copied, when none is ready.</param>
/// <param name="CopySizeBytes">How much copying that engine takes.</param>
public sealed record DebuggerAvailability(DebuggerLocation? Ready, string? WinDbgPackageFolder, string? WinDbgVersion, long CopySizeBytes);

/// <summary>
/// Finds and runs Microsoft's console debugger, cdb.exe, the engine behind WinDbg, to run "!analyze -v" on a dump.
/// </summary>
/// <remarks>
/// Two sources. The Windows SDK's "Debugging Tools for Windows" installs a cdb.exe that runs as is. The current
/// WinDbg (from the Microsoft Store or winget) includes cdb.exe too, but inside its app package, where Windows
/// doesn't allow other programs to start it; its engine files can be read, though, so they are copied once into
/// SystemTrace's own folder and run from there.
/// </remarks>
[SupportedOSPlatform("windows")]
public static class WindowsDebugger
{
    public const string SymbolServer = "https://msdl.microsoft.com/download/symbols";

    // What cdb needs from WinDbg's amd64 folder: the engine, symbol handling, and the extensions !analyze lives in.
    private static readonly string[] EngineFiles =
        ["cdb.exe", "dbgcore.dll", "dbgeng.dll", "dbghelp.dll", "dbgmodel.dll", "msdia140.dll", "srcsrv.dll", "symsrv.dll"];

    private static readonly string[] EngineFolders = ["winext", "winxp", "triage"];

    private const string PackageRepository = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages";

    /// <param name="copiedEngineFolder">Where a copied WinDbg engine lives (or will), e.g. %LOCALAPPDATA%\SystemTrace\debugger.</param>
    public static DebuggerAvailability Find(string copiedEngineFolder)
    {
        var (packageFolder, packageVersion) = FindWinDbgPackage();

        // A copy of the installed WinDbg's engine, made earlier. A copy of an older WinDbg still works, but use
        // the newest if WinDbg has been updated since.
        if (packageVersion is not null && File.Exists(Path.Combine(copiedEngineFolder, packageVersion, "cdb.exe")))
        {
            return new(new DebuggerLocation(Path.Combine(copiedEngineFolder, packageVersion, "cdb.exe"), $"WinDbg {packageVersion} (engine copied to SystemTrace's folder)", packageVersion), null, null, 0);
        }

        foreach (var programFiles in new[] { Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.ProgramFiles })
        {
            var sdk = Path.Combine(Environment.GetFolderPath(programFiles), "Windows Kits", "10", "Debuggers", "x64", "cdb.exe");
            if (File.Exists(sdk))
            {
                var version = FileVersionInfo.GetVersionInfo(sdk).FileVersion ?? "unknown version";
                return new(new DebuggerLocation(sdk, "Windows SDK Debugging Tools", version), null, null, 0);
            }
        }

        var existingCopy = Directory.Exists(copiedEngineFolder)
            ? Directory.GetDirectories(copiedEngineFolder).Where(d => File.Exists(Path.Combine(d, "cdb.exe"))).Order(StringComparer.Ordinal).LastOrDefault()
            : null;
        if (packageFolder is not null)
        {
            // Offer to copy the installed WinDbg's engine (even if an older copy exists, the newer one is better).
            return new(
                existingCopy is null ? null : Copied(existingCopy),
                packageFolder,
                packageVersion,
                EngineSize(Path.Combine(packageFolder, "amd64")));
        }

        return new(existingCopy is null ? null : Copied(existingCopy), null, null, 0);

        static DebuggerLocation Copied(string folder) =>
            new(Path.Combine(folder, "cdb.exe"), $"WinDbg {Path.GetFileName(folder)} (engine copied to SystemTrace's folder)", Path.GetFileName(folder));
    }

    /// <summary>Copies the installed WinDbg's debugger engine into <paramref name="copiedEngineFolder"/>\&lt;version&gt;.</summary>
    public static DebuggerLocation CopyWinDbgEngine(string packageFolder, string version, string copiedEngineFolder)
    {
        var source = Path.Combine(packageFolder, "amd64");
        var target = Path.Combine(copiedEngineFolder, version);
        var partial = target + ".partial";

        // Copy into a temporary folder and rename at the end, so an interrupted copy is never mistaken for a working one.
        if (Directory.Exists(partial))
        {
            Directory.Delete(partial, recursive: true);
        }

        Directory.CreateDirectory(partial);
        foreach (var file in EngineFiles)
        {
            File.Copy(Path.Combine(source, file), Path.Combine(partial, file));
        }

        foreach (var folder in EngineFolders)
        {
            CopyFolder(Path.Combine(source, folder), Path.Combine(partial, folder));
        }

        Directory.Move(partial, target);
        return new DebuggerLocation(Path.Combine(target, "cdb.exe"), $"WinDbg {version} (engine copied to SystemTrace's folder)", version);
    }

    /// <summary>Runs "!analyze -v" on a dump and returns everything the debugger printed.</summary>
    /// <param name="symbolCache">Folder for downloaded symbol files, reused across runs.</param>
    /// <param name="useSymbolServer">
    /// Download Windows' symbol files from Microsoft's public symbol server. Without them the debugger can't name
    /// functions inside Windows, and its conclusions are much weaker. Only symbol file names and IDs are sent; the dump stays here.
    /// </param>
    public static async Task<string> AnalyzeAsync(
        DebuggerLocation debugger, string dumpPath, string symbolCache, bool useSymbolServer, TimeSpan timeout, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(symbolCache);
        var symbols = useSymbolServer ? $"srv*{symbolCache}*{SymbolServer}" : $"srv*{symbolCache}";

        // ext.dll holds !analyze; a copied engine doesn't find it on its own, so it's loaded by path.
        var ext = Path.Combine(Path.GetDirectoryName(debugger.CdbPath)!, "winext", "ext.dll");
        var commands = File.Exists(ext) ? $".load {ext}; !analyze -v; q" : "!analyze -v; q";

        var start = new ProcessStartInfo(debugger.CdbPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            StandardOutputEncoding = Encoding.UTF8,
        };
        start.ArgumentList.Add("-z");
        start.ArgumentList.Add(dumpPath);
        start.ArgumentList.Add("-y");
        start.ArgumentList.Add(symbols);
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add(commands);

        using var process = Process.Start(start) ?? throw new InvalidOperationException("The debugger didn't start.");
        process.StandardInput.Close(); // If it ever waits for input, it gets end-of-file and exits instead of hanging.
        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var errors = process.StandardError.ReadToEndAsync(cancellationToken);

        using var timer = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timer.CancelAfter(timeout);
        try
        {
            await process.WaitForExitAsync(timer.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            if (cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            throw new TimeoutException($"The debugger didn't finish within {timeout.TotalMinutes:0} minutes.");
        }

        return await output + await errors;
    }

    private static (string? Folder, string? Version) FindWinDbgPackage()
    {
        // The package repository lists installed app packages for this user, with their install folders. Reading it
        // needs no administrator rights, unlike listing C:\Program Files\WindowsApps.
        using var packages = Registry.CurrentUser.OpenSubKey(PackageRepository);
        if (packages is null || NewestWinDbg(packages.GetSubKeyNames()) is not var (name, version))
        {
            return (null, null);
        }

        using var key = packages.OpenSubKey(name);
        var folder = key?.GetValue("PackageRootFolder") as string;
        return folder is not null && File.Exists(Path.Combine(folder, "amd64", "cdb.exe")) ? (folder, version.ToString()) : (null, null);
    }

    /// <summary>The newest x64 WinDbg among installed package names; null when WinDbg isn't installed, as on most PCs.</summary>
    internal static (string Name, Version Version)? NewestWinDbg(IEnumerable<string> packageNames) =>
        packageNames
            .Where(n => n.StartsWith("Microsoft.WinDbg_", StringComparison.Ordinal) && n.Contains("_x64_", StringComparison.Ordinal))
            .Select(n => Version.TryParse(n.Split('_')[1], out var v) ? (Name: n, Version: v) : ((string Name, Version Version)?)null)
            .Where(p => p is not null)
            .MaxBy(p => p!.Value.Version); // Nullable on purpose: MaxBy throws on an empty list of plain tuples.

    private static long EngineSize(string source)
    {
        try
        {
            return EngineFiles.Sum(f => new FileInfo(Path.Combine(source, f)).Length)
                + EngineFolders.Sum(d => new DirectoryInfo(Path.Combine(source, d)).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length));
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return 0;
        }
    }

    private static void CopyFolder(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.GetFiles(source))
        {
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)));
        }

        foreach (var folder in Directory.GetDirectories(source))
        {
            CopyFolder(folder, Path.Combine(target, Path.GetFileName(folder)));
        }
    }
}
