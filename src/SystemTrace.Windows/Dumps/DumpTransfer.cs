using System.Text;

namespace SystemTrace.Windows.Dumps;

/// <summary>
/// How crash dumps travel from the administrator helper to the normal app: for each dump the helper offers its name,
/// size and date, the app answers yes or no, and after a yes the contents follow. An empty name ends the transfer.
/// </summary>
/// <remarks>
/// The yes or no is the only thing the helper accepts from the app, so nothing running without administrator rights
/// can tell it what to read or make it write anywhere. All writing happens in <see cref="Receive"/>, without them.
/// </remarks>
public static class DumpTransfer
{
    /// <summary>The helper's side. Only reads from <paramref name="source"/>.</summary>
    public static void Send(Stream stream, DirectoryInfo source)
    {
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        foreach (var file in source.GetFiles("*.dmp"))
        {
            using var dump = file.OpenRead();
            var length = dump.Length;
            writer.Write(file.Name);
            writer.Write(length);
            writer.Write(file.LastWriteTimeUtc.Ticks);
            writer.Flush();
            if (reader.ReadBoolean())
            {
                Copy(dump, stream, length);
            }
        }

        writer.Write(string.Empty);
        writer.Flush();
    }

    /// <summary>The app's side. Saves dumps that <paramref name="destination"/> doesn't have yet (same name and size).</summary>
    /// <returns>How many were saved.</returns>
    /// <exception cref="InvalidDataException">The other side offered something that isn't a plain .dmp file name.</exception>
    /// <exception cref="IOException">The other side stopped before the end; the unfinished dump is removed.</exception>
    public static int Receive(Stream stream, string destination)
    {
        Directory.CreateDirectory(destination);
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        var saved = 0;
        while (reader.ReadString() is { Length: > 0 } name)
        {
            var length = reader.ReadInt64();
            var ticks = reader.ReadInt64();
            if (!IsPlainDumpName(name) || length < 0 || ticks < 0 || ticks > DateTime.MaxValue.Ticks)
            {
                throw new InvalidDataException($"The copy offered an unexpected file: {name}");
            }

            var target = Path.Combine(destination, name);
            var wanted = new FileInfo(target) is not { Exists: true } existing || existing.Length != length;
            writer.Write(wanted);
            writer.Flush();
            if (!wanted)
            {
                continue;
            }

            // Written under another name and renamed at the end, so half a dump is never mistaken for a whole one.
            var partial = target + ".partial";
            try
            {
                using (var file = File.Create(partial))
                {
                    Copy(stream, file, length);
                }

                File.SetLastWriteTimeUtc(partial, new DateTime(ticks, DateTimeKind.Utc));
                File.Move(partial, target, overwrite: true);
            }
            finally
            {
                File.Delete(partial);
            }

            saved++;
        }

        return saved;
    }

    // No folders, no "..", no "file.dmp:stream": only a name that stays inside the destination folder.
    private static bool IsPlainDumpName(string name) =>
        name.EndsWith(".dmp", StringComparison.OrdinalIgnoreCase) && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;

    private static void Copy(Stream from, Stream to, long length)
    {
        var buffer = new byte[81920];
        while (length > 0)
        {
            var read = from.Read(buffer, 0, (int)Math.Min(buffer.Length, length));
            if (read == 0)
            {
                throw new EndOfStreamException("The copy stopped before the end of a dump.");
            }

            to.Write(buffer, 0, read);
            length -= read;
        }
    }
}
