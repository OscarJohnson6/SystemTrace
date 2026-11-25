using System.Globalization;
using System.Text.Json.Serialization;

namespace SystemTrace.Core.Models;

/// <summary>A Windows stop code ("blue screen") and its four parameters.</summary>
[JsonConverter(typeof(BugCheckJsonConverter))]
public sealed record BugCheck(uint Code, ulong Parameter1, ulong Parameter2, ulong Parameter3, ulong Parameter4)
{
    // https://learn.microsoft.com/windows-hardware/drivers/debugger/bug-check-code-reference2
    private static readonly Dictionary<uint, string> KnownNames = new()
    {
        [0x0A] = "IRQL_NOT_LESS_OR_EQUAL",
        [0x1A] = "MEMORY_MANAGEMENT",
        [0x1E] = "KMODE_EXCEPTION_NOT_HANDLED",
        [0x3B] = "SYSTEM_SERVICE_EXCEPTION",
        [0x50] = "PAGE_FAULT_IN_NONPAGED_AREA",
        [0x7E] = "SYSTEM_THREAD_EXCEPTION_NOT_HANDLED",
        [0x9F] = "DRIVER_POWER_STATE_FAILURE",
        [0xD1] = "DRIVER_IRQL_NOT_LESS_OR_EQUAL",
        [0xEF] = "CRITICAL_PROCESS_DIED",
        [0xF7] = "DRIVER_OVERRAN_STACK_BUFFER",
        [0x116] = "VIDEO_TDR_FAILURE",
        [0x117] = "VIDEO_TDR_TIMEOUT_DETECTED",
        [0x124] = "WHEA_UNCORRECTABLE_ERROR",
        [0x133] = "DPC_WATCHDOG_VIOLATION",
        [0x139] = "KERNEL_SECURITY_CHECK_FAILURE",
    };

    // Stop codes whose first parameter names the failure subtype (e.g. 0x1A/0x41792 is a
    // specific page-table corruption). For these, crashes only match when Parameter1 matches too.
    // For other codes Parameter1 is an address or value that varies between otherwise identical crashes.
    private static readonly HashSet<uint> SubtypedCodes = [0x1A, 0x3B, 0x9F, 0x124, 0x133, 0x139];

    public string? Name => KnownNames.GetValueOrDefault(Code);

    /// <summary>The key used to decide whether two crashes are "the same" crash.</summary>
    public string Signature => SubtypedCodes.Contains(Code)
        ? string.Create(CultureInfo.InvariantCulture, $"0x{Code:X}/0x{Parameter1:X}")
        : string.Create(CultureInfo.InvariantCulture, $"0x{Code:X}");

    public override string ToString() => string.Create(
        CultureInfo.InvariantCulture,
        $"0x{Code:X} {Name ?? "UNKNOWN"} (0x{Parameter1:X}, 0x{Parameter2:X}, 0x{Parameter3:X}, 0x{Parameter4:X})");
}
