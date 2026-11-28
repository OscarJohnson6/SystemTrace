using System.Globalization;
using System.Text.RegularExpressions;
using SystemTrace.Core.Models;

namespace SystemTrace.Windows.Events;

/// <summary>An event as read from the Windows log, before interpretation.</summary>
internal sealed record RawWindowsEvent(
    string Provider,
    string Channel,
    int EventId,
    DateTimeOffset Timestamp,
    byte? Level,
    long? RecordId,
    IReadOnlyDictionary<string, string> Data,
    string? Message);

/// <summary>
/// Converts raw Windows events into normalized <see cref="DiagnosticEvent"/>s, extracting
/// the fields each kind of event is known to carry. Fields are looked up by name first and by
/// position second, since field names have differed across Windows versions.
/// </summary>
internal static partial class WindowsEventInterpreter
{
    /// <returns>Null if the event is not in the catalog.</returns>
    public static DiagnosticEvent? Interpret(RawWindowsEvent raw)
    {
        if (WindowsEventCatalog.Classify(raw.Provider, raw.Channel, raw.EventId) is not { } kind)
        {
            return null;
        }

        var result = new DiagnosticEvent(raw.Provider, raw.Channel, raw.EventId, raw.Timestamp, MapLevel(raw.Level), kind)
        {
            RecordId = raw.RecordId,
            Message = raw.Message,
            Data = raw.Data,
        };

        var data = raw.Data;
        return kind switch
        {
            EventKind.UnexpectedShutdown => result with
            {
                BugCheck = ParseKernelPowerBugCheck(data),
                PowerButtonPressed = Get(data, "PowerButtonTimestamp") is { } stamp
                    && TryParseNumber(stamp, out var ticks) && ticks != 0,
            },
            EventKind.BugCheckReport => result with
            {
                BugCheck = Get(data, "param1", "0") is { } text ? ParseBugCheckText(text) : null,
                FilePath = NullIfEmpty(Get(data, "param2", "1")),
            },
            EventKind.ApplicationCrash => result with { Subject = Get(data, "AppName", "0") },
            EventKind.ServiceFailure => result with { Subject = Get(data, "param1", "0") },
            EventKind.RequestedShutdown => result with
            {
                Subject = StripMachineSuffix(Get(data, "param1", "0")),
                Detail = DescribeShutdownRequest(Get(data, "param5", "4"), Get(data, "param3", "2")),
            },
            // PCIe errors (the usual WHEA 17) name the reporting device; other error sources may not.
            EventKind.HardwareError => result with { Subject = NullIfEmpty(Get(data, "PrimaryDeviceName")) },
            EventKind.TracingSessionFailure => result with { Subject = NormalizeSessionName(Get(data, "SessionName", "0")) },
            EventKind.UpdateFailure => result with { Subject = Get(data, "updateTitle", "1") },
            EventKind.DisplayDriverRecovery => result with { Subject = Get(data, "0") },
            EventKind.HardwareTest => result with { Subject = MemoryTestName, Test = ParseMemoryTest(data) },
            EventKind.SystemChange => InterpretChange(raw, result),
            _ => result,
        };
    }

    /// <summary>
    /// Kernel-Power 41 stores the stop code in decimal and its parameters in hex.
    /// A code of 0 means the restart had no bugcheck.
    /// </summary>
    internal static BugCheck? ParseKernelPowerBugCheck(IReadOnlyDictionary<string, string> data)
    {
        if (Get(data, "BugcheckCode") is not { } codeText || !TryParseNumber(codeText, out var code) || code == 0)
        {
            return null;
        }

        return new BugCheck(
            (uint)code,
            ParameterOrZero(data, "BugcheckParameter1"),
            ParameterOrZero(data, "BugcheckParameter2"),
            ParameterOrZero(data, "BugcheckParameter3"),
            ParameterOrZero(data, "BugcheckParameter4"));
    }

    /// <summary>Parses the WER bugcheck text: "0x0000001a (0x0000000000041792, 0x..., 0x..., 0x...)".</summary>
    internal static BugCheck? ParseBugCheckText(string text)
    {
        var match = BugCheckTextPattern().Match(text);
        if (!match.Success)
        {
            return null;
        }

        var values = new ulong[5];
        for (var i = 0; i < values.Length; i++)
        {
            if (!TryParseNumber(match.Groups[i + 1].Value, out values[i]))
            {
                return null;
            }
        }

        return values[0] == 0 ? null : new BugCheck((uint)values[0], values[1], values[2], values[3], values[4]);
    }

    /// <summary>Accepts "0x"-prefixed hex or plain decimal, as Windows events use both.</summary>
    internal static bool TryParseNumber(string text, out ulong value)
    {
        var trimmed = text.Trim();
        return trimmed.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? ulong.TryParse(trimmed.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value)
            : ulong.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    // https://learn.microsoft.com/windows/win32/wes/eventschema-leveltype-complextype
    private static EventSeverity MapLevel(byte? level) => level switch
    {
        1 => EventSeverity.Critical,
        2 => EventSeverity.Error,
        3 => EventSeverity.Warning,
        0 or 4 => EventSeverity.Information,
        5 => EventSeverity.Verbose,
        _ => EventSeverity.Unknown,
    };

    private static ulong ParameterOrZero(IReadOnlyDictionary<string, string> data, string key) =>
        Get(data, key) is { } text && TryParseNumber(text, out var value) ? value : 0;

    private static string? Get(IReadOnlyDictionary<string, string> data, params string[] keys)
    {
        foreach (var key in keys)
        {
            if (data.TryGetValue(key, out var value))
            {
                return value;
            }
        }

        return null;
    }

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    internal const string MemoryTestName = "Windows Memory Diagnostic";

    /// <summary>
    /// MemoryDiagnostics-Results fields (in UserData): CompletionType Pass/Fail/Aborted, NumBadPages,
    /// TestCount (passes run) and MemorySize (MB tested).
    /// </summary>
    internal static HardwareTestResult ParseMemoryTest(IReadOnlyDictionary<string, string> data)
    {
        var outcome = Get(data, "CompletionType") switch
        {
            "Pass" => TestOutcome.Passed,
            "Fail" => TestOutcome.Failed,
            _ => TestOutcome.Aborted,
        };

        int? Number(string key) =>
            Get(data, key) is { } text && int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;
        var badPages = Number("NumBadPages");
        var passes = Number("TestCount");
        var megabytes = Number("MemorySize");

        var parts = new List<string>();
        if (passes is { } p)
        {
            parts.Add(p == 1 ? "1 pass" : $"{p} passes");
        }

        if (megabytes is { } mb)
        {
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"over {mb / 1024.0:0.0} GiB"));
        }

        var summary = string.Join(" ", parts);
        if (badPages is { } bad)
        {
            summary += (summary.Length == 0 ? string.Empty : ", ") + (bad == 1 ? "1 bad page" : $"{bad} bad pages");
        }

        return new HardwareTestResult(MemoryTestName, outcome, badPages, summary);
    }

    /// <summary>User32 1074 appends the machine name: "C:\...\shutdown.exe (DESKTOP-ABC)".</summary>
    internal static string? StripMachineSuffix(string? process) =>
        NullIfEmpty(process is null ? null : TrailingParenthesesPattern().Replace(process, string.Empty));

    private static string? DescribeShutdownRequest(string? type, string? reason) =>
        (NullIfEmpty(type), NullIfEmpty(reason)) switch
        {
            (null, null) => null,
            ({ } t, null) => t,
            (null, { } r) => r,
            ({ } t, { } r) => $"{t}: {r}",
        };

    [GeneratedRegex(@"\s*\([^()]*\)$")]
    private static partial Regex TrailingParenthesesPattern();

    /// <summary>
    /// Tracing sessions started per process get a process-ID suffix ("RdClientAutoTrace-14980").
    /// Replacing it lets repeated failures of the same session group together; the raw name stays in Data.
    /// </summary>
    internal static string? NormalizeSessionName(string? name) =>
        name is null ? null : TrailingProcessIdPattern().Replace(name, "-*");

    [GeneratedRegex(@"-\d+$")]
    private static partial Regex TrailingProcessIdPattern();

    [GeneratedRegex(@"^\s*(0x[0-9a-fA-F]+)\s*\(\s*(0x[0-9a-fA-F]+)\s*,\s*(0x[0-9a-fA-F]+)\s*,\s*(0x[0-9a-fA-F]+)\s*,\s*(0x[0-9a-fA-F]+)\s*\)")]
    private static partial Regex BugCheckTextPattern();

    // ---- System changes ----

    private static DiagnosticEvent InterpretChange(RawWindowsEvent raw, DiagnosticEvent result)
    {
        var data = raw.Data;
        switch (raw.Provider)
        {
            case "Microsoft-Windows-WindowsUpdateClient" when Get(data, "updateTitle", "0") is { } title:
                var update = ParseUpdateTitle(title);
                return result with { Subject = update.Name, Change = update };

            case "Service Control Manager" when NullIfEmpty(Get(data, "ServiceName", "0")) is { } service:
                var type = Get(data, "ServiceType", "2") ?? string.Empty;
                var isDriver = type.Contains("driver", StringComparison.OrdinalIgnoreCase);
                return result with
                {
                    Subject = service,
                    FilePath = NullIfEmpty(Get(data, "ImagePath", "1")),
                    Detail = NullIfEmpty(type),
                    Change = new SystemChange(isDriver ? ChangeType.DriverInstalled : ChangeType.ServiceInstalled, service, null, Minor: false),
                };

            // Classic event with unnamed fields: product name, version, language, status, manufacturer.
            case "MsiInstaller" when NullIfEmpty(Get(data, "0")) is { } product:
                var status = Get(data, "3");
                return result with
                {
                    Subject = product,
                    Detail = status is null or "0" ? NullIfEmpty(Get(data, "4")) : $"installer status {status}",
                    Change = new SystemChange(
                        raw.EventId == 1034 ? ChangeType.ProgramRemoved : ChangeType.ProgramInstalled, product, NullIfEmpty(Get(data, "1")), Minor: false),
                };

            default:
                return result;
        }
    }

    /// <summary>
    /// Classifies a Windows Update title. Drivers arrive as "Vendor - Class - Version"; Defender definitions and
    /// Store apps are routine (minor). The KB number or version is pulled out so repeated updates of the same
    /// thing share a name.
    /// </summary>
    internal static SystemChange ParseUpdateTitle(string title)
    {
        title = title.Trim();
        if (DefenderDefinitionsPattern().Match(title) is { Success: true } defender)
        {
            return new SystemChange(ChangeType.WindowsUpdate, "Microsoft Defender security intelligence", defender.Groups[1].Value, Minor: true);
        }

        // Store app updates are titled by product ID: "9NRZT3Q9R3DL-Microsoft.WindowsAppRuntime.2".
        if (StoreAppPattern().Match(title) is { Success: true } store)
        {
            return new SystemChange(ChangeType.WindowsUpdate, store.Groups[1].Value, null, Minor: true);
        }

        if (DriverTitlePattern().Match(title) is { Success: true } driver)
        {
            return new SystemChange(ChangeType.DriverUpdate, $"{driver.Groups[1].Value.Trim()} - {driver.Groups[2].Value.Trim()}", driver.Groups[3].Value, Minor: false);
        }

        var kb = KbPattern().Match(title);
        return new SystemChange(ChangeType.WindowsUpdate, title, kb.Success ? kb.Value : null, Minor: false);
    }

    [GeneratedRegex(@"^Security Intelligence Update for Microsoft Defender Antivirus.*\(Version ([0-9.]+)\)", RegexOptions.IgnoreCase)]
    private static partial Regex DefenderDefinitionsPattern();

    [GeneratedRegex(@"^[0-9A-Z]{12}-(.+)$")]
    private static partial Regex StoreAppPattern();

    // "NVIDIA - Display - 32.0.15.6094", "Intel Corporation - Extension - 2.1.0.5": vendor, class, version.
    [GeneratedRegex(@"^(.+?) - (.+?) - ([0-9][0-9.]*)$")]
    private static partial Regex DriverTitlePattern();

    [GeneratedRegex(@"KB\d{6,8}")]
    private static partial Regex KbPattern();
}
