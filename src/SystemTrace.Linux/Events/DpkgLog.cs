using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using SystemTrace.Core.Models;

namespace SystemTrace.Linux.Events;

/// <summary>What Debian's package tool logged as installed, updated or removed: /var/log/dpkg.log and its older, compressed parts.</summary>
internal static partial class DpkgLog
{
    public const string Channel = "dpkg";

    public static EventSourceResult Read(string folder, DateTimeOffset? since, List<DiagnosticEvent> events)
    {
        var before = events.Count;
        try
        {
            var files = Directory.Exists(folder) ? Directory.GetFiles(folder, "dpkg.log*") : [];
            if (files.Length == 0)
            {
                return new EventSourceResult(Channel, EventSourceStatus.NotFound, 0, "This system has no dpkg log, so installed packages can't be listed.");
            }

            DateTimeOffset? oldest = null;
            foreach (var file in files)
            {
                using var stream = File.OpenRead(file);
                using Stream content = file.EndsWith(".gz", StringComparison.Ordinal) ? new GZipStream(stream, CompressionMode.Decompress) : stream;
                using var reader = new StreamReader(content);
                while (reader.ReadLine() is { } line)
                {
                    if (Time(line) is not { } time)
                    {
                        continue;
                    }

                    oldest = oldest is null || time < oldest ? time : oldest;
                    if ((since is null || time >= since) && Parse(line) is { } change)
                    {
                        events.Add(change);
                    }
                }
            }

            return new EventSourceResult(Channel, EventSourceStatus.Read, events.Count - before, null) { OldestRecord = oldest };
        }
        catch (UnauthorizedAccessException)
        {
            return new EventSourceResult(Channel, EventSourceStatus.AccessDenied, events.Count - before, "Your user may not read the dpkg log.");
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException)
        {
            return new EventSourceResult(Channel, EventSourceStatus.Failed, events.Count - before, ex.Message);
        }
    }

    /// <param name="line">e.g. "2026-11-08 16:42:31 upgrade fio:arm64 3.38-1 3.39-1".</param>
    public static DiagnosticEvent? Parse(string line)
    {
        if (Time(line) is not { } time || line.Split(' ') is not [_, _, var action, var package, var old, var current, ..])
        {
            return null;
        }

        var name = package.Split(':')[0];
        var driver = Driver().IsMatch(name);
        ChangeType? type = action switch
        {
            "install" or "upgrade" => driver ? ChangeType.DriverUpdate : ChangeType.ProgramInstalled,
            "remove" => ChangeType.ProgramRemoved,
            _ => null,
        };
        if (type is null)
        {
            return null;
        }

        var version = type == ChangeType.ProgramRemoved ? old : current;
        return new DiagnosticEvent("dpkg", Channel, 0, time, EventSeverity.Information, EventKind.SystemChange)
        {
            // The log has no record numbers, and lines move to other files, so the line itself is the identity.
            RecordId = BitConverter.ToInt64(SHA256.HashData(Encoding.UTF8.GetBytes(line))) & long.MaxValue,
            Subject = name,
            Message = line,
            Change = new SystemChange(type.Value, name, Known(version), Minor: !driver && Part().IsMatch(name))
            {
                PreviousVersion = type == ChangeType.ProgramRemoved ? null : Known(old),
            },
        };
    }

    private static string? Known(string version) => version == "<none>" ? null : version;

    // Written in the PC's own time, without a zone.
    private static DateTimeOffset? Time(string line) =>
        line.Length > 19 && DateTime.TryParseExact(line.AsSpan(0, 19), "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)
            ? new DateTimeOffset(DateTime.SpecifyKind(time, DateTimeKind.Local))
            : null;

    // The kernel, firmware and graphics drivers: code that can take the whole system down.
    [GeneratedRegex(@"^(linux-image-|raspi-firmware|firmware-|nvidia-driver|nvidia-kernel|libgl1-mesa-dri|mesa-vulkan-drivers|xserver-xorg-video-)|(-dkms|-microcode)$")]
    private static partial Regex Driver();

    // Parts that come along with a program someone chose; listing each would bury it.
    [GeneratedRegex(@"^(lib|python3-|fonts-|gir1\.2-|linux-headers-|linux-kbuild-)|-(dev|doc|data|common|locale|locales)$")]
    private static partial Regex Part();
}
