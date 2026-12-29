using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.Versioning;
using SystemTrace.Core.Interfaces;
using SystemTrace.Core.Models;

namespace SystemTrace.Linux.Events;

/// <summary>
/// Reads systemd's journal through "journalctl", which every systemd system has, and Debian's package log. The journal's
/// files have no promised format; journalctl's JSON does.
/// </summary>
[SupportedOSPlatform("linux")]
public sealed class LinuxEventLogProvider : IEventLogProvider
{
    public string CatalogVersion => JournalCatalog.Version;

    public async Task<EventCollectionResult> CollectAsync(DateTimeOffset? since, CancellationToken cancellationToken = default)
    {
        var events = new List<DiagnosticEvent>();
        var journal = await ReadJournalAsync(since, events, cancellationToken);
        var packages = await Task.Run(() => DpkgLog.Read("/var/log", since, events), cancellationToken);
        return new EventCollectionResult(since, events, [journal, packages]);
    }

    private static async Task<EventSourceResult> ReadJournalAsync(DateTimeOffset? since, List<DiagnosticEvent> events, CancellationToken cancellationToken)
    {
        EventSourceResult Result(EventSourceStatus status, string? detail) => new(LogCoverage.CrashLog, status, 0, detail);
        try
        {
            var listed = await RunAsync(["--list-boots"], cancellationToken);
            if (Problem(listed) is var (status, reason))
            {
                return Result(status, reason);
            }

            var boots = JournalBoots.Parse(listed.Output);
            if (boots.Count == 0)
            {
                return Result(EventSourceStatus.Failed, "journalctl listed no starts of this system.");
            }

            var from = since is null ? [] : new[] { $"--since=@{since.Value.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)}" };
            var logged = await RunAsync([.. Json(JournalCatalog.Fields), .. from, .. AnyOf(JournalCatalog.Matches)], cancellationToken);

            // Not limited by "since": whether a start ended properly is known only once the next one began.
            var shutdowns = await RunAsync([.. Json(["MESSAGE_ID", "UNIT"]), .. AnyOf(JournalBoots.ShutdownMatches)], cancellationToken);
            if ((Problem(logged) ?? Problem(shutdowns)) is var (laterStatus, laterReason))
            {
                return Result(laterStatus, laterReason);
            }

            var found = JournalCatalog.Interpret(Records(logged.Output))
                .Concat(JournalBoots.UncleanEnds(boots, Records(shutdowns.Output)).Where(e => since is null || e.Timestamp >= since))
                .ToList();
            events.AddRange(found);
            string?[] limits =
            [
                ForgetsAtRestart(boots) ? ForgetsText : null,
                LogsProgramCrashes(SysFs.ReadOrNull("/proc/sys/debug/exception-trace"), SysFs.ReadOrNull("/proc/sys/kernel/core_pattern")) ? null : NoProgramCrashesText,
            ];
            var detail = string.Join(' ', limits.OfType<string>());
            return new EventSourceResult(LogCoverage.CrashLog, EventSourceStatus.Read, found.Count, detail.Length == 0 ? null : detail)
            {
                OldestRecord = boots.Min(b => b.First),
            };
        }
        catch (Win32Exception)
        {
            return Result(EventSourceStatus.NotFound, "This system has no journalctl, so its log can't be read.");
        }
    }

    private const string ForgetsText =
        "This system keeps its log in memory and loses it at every restart, so a crash before the last start can't be seen. "
        + "The setting is Storage= in journald.conf.";

    private const string NoProgramCrashesText =
        "This system doesn't log it when a program crashes, so those can't be seen either. Installing systemd-coredump would log them.";

    /// <summary>
    /// The kernel mentions crashed programs only when told to, which is usual on PCs but not on ARM boards, and systemd
    /// only when its crash handler is installed. Files that can't be read say nothing, so then it isn't claimed.
    /// </summary>
    internal static bool LogsProgramCrashes(string? exceptionTrace, string? corePattern) =>
        exceptionTrace?.Trim() != "0" || corePattern is null || corePattern.Contains("systemd-coredump", StringComparison.Ordinal);

    // Raspberry Pi OS does this to spare its SD card. A log on disk would be in /var/log/journal.
    private static bool ForgetsAtRestart(IReadOnlyList<JournalBoot> boots)
    {
        try
        {
            return boots.Count == 1 && !(Directory.Exists("/var/log/journal")
                && Directory.EnumerateFiles("/var/log/journal", "*.journal", SearchOption.AllDirectories).Any());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false; // Not known, so not claimed.
        }
    }

    private static IEnumerable<string> Json(IEnumerable<string> fields) => ["--output=json", $"--output-fields={string.Join(',', fields)}"];

    private static IEnumerable<string> AnyOf(IEnumerable<string> matches) => matches.SelectMany((m, i) => i == 0 ? new[] { m } : ["+", m]);

    private static IEnumerable<JournalRecord> Records(string output) =>
        output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(JournalRecord.Parse).OfType<JournalRecord>();

    /// <summary>
    /// What journalctl said instead of an answer. Without permission it can still show the user's own records and succeed,
    /// so its hint has to be read: "no crashes" from half a log would be wrong.
    /// </summary>
    internal static (EventSourceStatus Status, string Reason)? Problem((int ExitCode, string Output, string Errors) run)
    {
        if (run.Errors.Contains("insufficient permissions", StringComparison.Ordinal)
            || run.Errors.Contains("not seeing messages from other users", StringComparison.Ordinal))
        {
            return (EventSourceStatus.AccessDenied, "Your user may not read the system's log. An administrator can allow it by adding you to the systemd-journal group.");
        }

        if (run.Errors.Contains("No journal files were found", StringComparison.Ordinal))
        {
            return (EventSourceStatus.NotFound, "This system has no systemd journal.");
        }

        return run.ExitCode == 0 ? null : (EventSourceStatus.Failed, $"journalctl failed: {run.Errors.Trim()}");
    }

    private static async Task<(int ExitCode, string Output, string Errors)> RunAsync(IEnumerable<string> arguments, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo("journalctl") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        start.ArgumentList.Add("--no-pager");
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        // English messages and one date format, whatever this PC's language and time zone.
        start.Environment["LC_ALL"] = "C";
        start.Environment["TZ"] = "UTC";

        using var process = Process.Start(start) ?? throw new Win32Exception();
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var errors = process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);
            return (process.ExitCode, await output, await errors);
        }
        catch (OperationCanceledException)
        {
            process.Kill();
            throw;
        }
    }
}
