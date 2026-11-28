using System.Globalization;
using SystemTrace.Core.Models;

namespace SystemTrace.Windows.Events;

/// <summary>
/// The Windows events SystemTrace collects. An event is identified by provider, channel
/// and ID together: event ID 1001 alone could be a bugcheck report or an ordinary
/// application fault bucket from a different provider.
/// </summary>
internal static class WindowsEventCatalog
{
    public const string SystemChannel = "System";
    public const string ApplicationChannel = "Application";
    public const string KernelEventTracingChannel = "Microsoft-Windows-Kernel-EventTracing/Admin";

    public sealed record Entry(string Provider, string Channel, IReadOnlyList<int> EventIds, EventKind Kind);

    public static IReadOnlyList<Entry> Entries { get; } =
    [
        new("Microsoft-Windows-Kernel-Power", SystemChannel, [41], EventKind.UnexpectedShutdown),
        new("EventLog", SystemChannel, [6008], EventKind.DirtyShutdown),
        new("Microsoft-Windows-WER-SystemErrorReporting", SystemChannel, [1001], EventKind.BugCheckReport),
        new("User32", SystemChannel, [1074], EventKind.RequestedShutdown),
        new("volmgr", SystemChannel, [161, 162], EventKind.CrashDumpStatus),
        new("Microsoft-Windows-WHEA-Logger", SystemChannel, [17, 18, 19], EventKind.HardwareError),
        new("Display", SystemChannel, [4101], EventKind.DisplayDriverRecovery),
        new("Microsoft-Windows-WindowsUpdateClient", SystemChannel, [20], EventKind.UpdateFailure),
        new("Service Control Manager", SystemChannel, [7000, 7031], EventKind.ServiceFailure),
        // 1101 passed, 1102 failed, 1103 aborted. (1201/1202 only repeat pass/fail without the details.)
        new("Microsoft-Windows-MemoryDiagnostics-Results", SystemChannel, [1101, 1102, 1103], EventKind.HardwareTest),
        new("Application Error", ApplicationChannel, [1000], EventKind.ApplicationCrash),
        // Changes: 19 = update installed, 7045 = service (often a driver) registered, MsiInstaller 1033/1034 = product installed/removed.
        new("Microsoft-Windows-WindowsUpdateClient", SystemChannel, [19], EventKind.SystemChange),
        new("Service Control Manager", SystemChannel, [7045], EventKind.SystemChange),
        new("MsiInstaller", ApplicationChannel, [1033, 1034], EventKind.SystemChange),
        new("Microsoft-Windows-Kernel-EventTracing", KernelEventTracingChannel, [2], EventKind.TracingSessionFailure),
    ];

    private static readonly Dictionary<(string Provider, string Channel, int EventId), EventKind> Lookup =
        Entries
            .SelectMany(e => e.EventIds.Select(id => (Key: (e.Provider, e.Channel, id), e.Kind)))
            .ToDictionary(x => x.Key, x => x.Kind);

    /// <summary>
    /// Bump when <see cref="WindowsEventInterpreter"/> extracts fields differently, so stored history is re-interpreted.
    /// </summary>
    private const int InterpreterVersion = 3;

    /// <summary>A fingerprint of the catalog entries and interpreter version; changes whenever either does.</summary>
    public static string Version { get; } = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(
        System.Text.Encoding.UTF8.GetBytes(
            string.Join(";", Entries.Select(e => $"{e.Provider}|{e.Channel}|{string.Join(',', e.EventIds)}|{e.Kind}"))
            + $";interpreter={InterpreterVersion}")))[..12];

    public static IEnumerable<string> Channels => Entries.Select(e => e.Channel).Distinct(StringComparer.Ordinal);

    public static IEnumerable<int> EventIdsFor(string channel) =>
        Entries.Where(e => e.Channel == channel).SelectMany(e => e.EventIds).Distinct().Order();

    /// <summary>
    /// The event-log query for one channel. Filters on event ID and time only; the event log's
    /// XPath subset makes provider matching awkward, so that happens in <see cref="Classify"/>.
    /// </summary>
    public static string BuildXPath(string channel, DateTimeOffset? since)
    {
        var ids = string.Join(" or ", EventIdsFor(channel).Select(id => $"EventID={id}"));
        var time = since is null
            ? string.Empty
            : $" and TimeCreated[@SystemTime>='{since.Value.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture)}']";
        return $"*[System[({ids}){time}]]";
    }

    public static EventKind? Classify(string provider, string channel, int eventId) =>
        Lookup.TryGetValue((provider, channel, eventId), out var kind) ? kind : null;
}
