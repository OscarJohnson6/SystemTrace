using System.Text.RegularExpressions;
using SystemTrace.Core.Models;

namespace SystemTrace.Core.Analysis;

/// <summary>
/// Everyday wording for what Windows logged, for people who don't read event IDs. The exact code, message or name is
/// always shown somewhere next to it, so nothing is hidden by the simpler words.
/// </summary>
public static partial class PlainText
{
    /// <summary>What a crash means in a sentence. Unknown stop codes say so instead of guessing.</summary>
    public static string Crash(CrashIncident crash) => crash.Kind switch
    {
        CrashKind.ForcedPowerOff => "The power button was held to turn the PC off, usually because it had frozen",
        CrashKind.UnexplainedShutdown => "The PC went off without shutting down, and the logs give no reason",
        _ => crash.BugCheck?.Code switch
        {
            0x0A or 0xD1 => "A driver used memory it isn't allowed to use",
            0x1A => "Windows found its memory records damaged",
            0x1E or 0x7E => "Something inside Windows or a driver failed and nothing caught it",
            0x3B => "Windows hit an error while doing something for a program",
            0x50 => "Windows needed data in memory that wasn't there",
            0x9F => "A driver got stuck while the PC was going to sleep, waking or shutting down",
            0xEF => "A program Windows can't run without stopped",
            0xF7 => "A driver wrote more data than fits, so Windows stopped to be safe",
            0x116 or 0x117 => "The graphics driver stopped answering and couldn't be restarted",
            0x124 => "The hardware itself reported a fault",
            0x133 => "A driver took too long to answer, so Windows stopped",
            0x139 => "Windows found some of its own data damaged",
            _ => "Windows stopped with an error SystemTrace has no plain explanation for",
        },
    };

    /// <summary>Where it was logged, e.g. "WHEA-Logger 17". Linux logs have no event numbers, so there it's only the name.</summary>
    public static string Source(string provider, int eventId) =>
        eventId == 0 ? provider : string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{provider} {eventId}");

    /// <summary>A repeated event in a few words, naming what it was about when the log says.</summary>
    public static string Event(EventKind kind, int eventId, string? subject)
    {
        var name = string.IsNullOrWhiteSpace(subject) ? null : subject.Trim();
        return kind switch
        {
            EventKind.ApplicationCrash => $"{name ?? "A program"} closed by itself",
            EventKind.ServiceFailure when eventId == 7031 => $"The service {name ?? "(unnamed)"} stopped by itself",
            EventKind.ServiceFailure when eventId == 0 => $"The service {name ?? "(unnamed)"} failed",
            EventKind.OutOfMemory => $"Memory ran out, and {name ?? "a program"} was ended",
            EventKind.DiskError => $"The drive {name ?? "(unnamed)"} had an error",
            EventKind.LowPower => "The power supply's voltage dropped too low",
            EventKind.ServiceFailure => $"The service {name ?? "(unnamed)"} didn't start",
            EventKind.UpdateFailure => $"An update failed: {name ?? "name not logged"}",
            EventKind.HardwareError => name is null ? "The hardware reported an error" : $"Hardware error from {Device(name)}",
            EventKind.DisplayDriverRecovery => "The graphics driver stopped answering and was restarted",
            EventKind.TracingSessionFailure => $"Windows couldn't start a background log{(name is null ? string.Empty : $": {name}")}",
            _ => EventKindText.Describe(kind) + (name is null ? string.Empty : $": {name}"),
        };
    }

    /// <summary>
    /// "PCI\VEN_8086&amp;DEV_1234..." as "an Intel device (8086:1234)". Windows logs only the numbers here; the maker is
    /// certain from them, the model isn't, so the numbers stay to look it up.
    /// </summary>
    public static string Device(string name)
    {
        var id = PciId().Match(name);
        if (!id.Success)
        {
            return name;
        }

        var maker = id.Groups[1].Value.ToUpperInvariant() switch
        {
            "8086" => "an Intel",
            "10DE" => "an NVIDIA",
            "1002" or "1022" => "an AMD",
            "10EC" => "a Realtek",
            "144D" => "a Samsung",
            "1B21" => "an ASMedia",
            _ => "a PCI",
        };
        return $"{maker} device ({id.Groups[1].Value}:{id.Groups[2].Value})";
    }

    [GeneratedRegex(@"VEN_([0-9A-F]{4})&DEV_([0-9A-F]{4})", RegexOptions.IgnoreCase)]
    private static partial Regex PciId();

    /// <summary>What an installed thing is, or null when SystemTrace doesn't know. Null is shown as blank, never as a guess.</summary>
    public static string? Change(ChangeType type, string name)
    {
        bool Has(params string[] words) => words.Any(w => name.Contains(w, StringComparison.OrdinalIgnoreCase));

        // Driver updates arrive as "Maker - Class - Version", where the class says what the driver is for.
        if (type == ChangeType.DriverUpdate)
        {
            return name.StartsWith("linux-image", StringComparison.Ordinal) ? "The Linux kernel, the core of the system."
                : Has("- Display", "mesa", "nvidia", "xserver-xorg-video") ? "Runs the graphics card. Games and video depend on it."
                : Has("- Net", "Bluetooth") ? "Runs the network or Bluetooth."
                : Has("- MEDIA", "Audio", "SoftwareComponent - Realtek") ? "Runs the sound."
                : Has("- Firmware", "firmware", "microcode") ? "Updates software stored inside the hardware itself."
                : Has("SCSIAdapter", "HDC", "Storage") ? "Runs the drives or their controller."
                : "A driver: lets the system use a piece of hardware.";
        }

        if (type == ChangeType.WindowsUpdate)
        {
            return Has("Defender") && Has("intelligence", "definition") ? "New virus descriptions for Windows' own virus scanner."
                : Has("Malicious Software Removal") ? "Microsoft's monthly tool that looks for common malware."
                : Has(".NET") ? "Updates a part of Windows that many programs need to run."
                : Has("Servicing Stack") ? "Updates the part of Windows that installs updates."
                : Has("Cumulative Update", "Security Update") ? "Monthly update with security and other fixes for Windows."
                : Has("Feature update") ? "A new version of Windows."
                : null;
        }

        return type switch
        {
            _ when Has("Anti-Cheat", "AntiCheat", "BEDaisy", "BattlEye") => "Anti-cheat that online games install to block cheating.",
            _ when Has("Visual C++") => "Files that many programs and games need to run.",
            _ when Has(".NET") => "A part that many programs need to run.",
            ChangeType.DriverInstalled when Has("cpuz") => "Lets the CPU-Z program read details of the processor.",
            ChangeType.DriverInstalled => "A driver a program registered. It runs inside Windows itself.",
            ChangeType.ServiceInstalled => "Runs in the background, usually as part of a program.",
            _ => null,
        };
    }
}
