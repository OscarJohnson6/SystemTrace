using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;
using SystemTrace.Core.Models;

namespace SystemTrace.Core.Analysis;

/// <summary>
/// Reads the header of a 64-bit Windows kernel crash dump ("PAGEDU64"): the files in %SystemRoot%\Minidump and
/// MEMORY.DMP. No debugger or symbols needed, and it works on any OS, since it's just bytes.
/// </summary>
/// <remarks>
/// Layout of DUMP_HEADER64, as documented by Microsoft's debugger headers (and used by ReactOS and Volatility).
/// Offsets are from the start of the file:
/// <code>
/// 0x000 "PAGE"  0x004 "DU64"  0x008 MajorVersion  0x00C MinorVersion (the build number)
/// 0x030 MachineImageType  0x034 NumberProcessors  0x038 BugCheckCode  0x040..0x058 BugCheckParameter1-4
/// 0xF98 DumpType  0xFA8 SystemTime (FILETIME, UTC)
/// </code>
/// A small dump (DumpType 4) continues at 0x2000 with a TRIAGE_DUMP64 whose 0x38 and 0x3C fields locate the
/// string pool that names the loaded drivers.
/// </remarks>
public static partial class KernelDumpReader
{
    public const int HeaderSize = 0x2000;
    private const uint SmallDump = 4;

    /// <exception cref="FormatException">Not a 64-bit kernel dump, or too short to be one.</exception>
    public static DumpHeaderInfo Read(Stream stream)
    {
        if (stream.Length < HeaderSize)
        {
            throw new FormatException($"The file is {stream.Length} bytes, shorter than a dump header ({HeaderSize} bytes). It may be incomplete.");
        }

        var header = new byte[HeaderSize];
        stream.Position = 0;
        stream.ReadExactly(header);
        if (header.AsSpan(0, 4).SequenceEqual("MDMP"u8))
        {
            throw new FormatException("This is an application (user-mode) dump, not a kernel crash dump.");
        }

        if (!header.AsSpan(0, 8).SequenceEqual("PAGEDU64"u8))
        {
            throw new FormatException(header.AsSpan(0, 8).SequenceEqual("PAGEDUMP"u8)
                ? "This is a 32-bit kernel dump, which isn't supported."
                : "Not a Windows kernel crash dump (it doesn't start with PAGEDU64).");
        }

        uint U32(int offset) => BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(offset));
        ulong U64(int offset) => BinaryPrimitives.ReadUInt64LittleEndian(header.AsSpan(offset));

        var bugCheck = new BugCheck(U32(0x38), U64(0x40), U64(0x48), U64(0x50), U64(0x58));
        var dumpType = U32(0xF98);
        var fileTime = (long)U64(0xFA8);
        DateTimeOffset? crashTime = fileTime > 0 && fileTime < DateTime.MaxValue.ToFileTimeUtc()
            ? DateTimeOffset.FromFileTime(fileTime)
            : null;

        var drivers = dumpType == SmallDump ? ReadDriverNames(stream) : [];
        return new DumpHeaderInfo(U32(0x08), U32(0x0C), Machine(U32(0x30)), U32(0x34), bugCheck, dumpType, crashTime, drivers);
    }

    // IMAGE_FILE_MACHINE_* values.
    private static string? Machine(uint value) => value switch
    {
        0x8664 => "x64",
        0xAA64 => "ARM64",
        _ => null,
    };

    /// <summary>
    /// Driver file names from a small dump's string pool. The pool holds one length-prefixed UTF-16 name per loaded
    /// (and recently unloaded) driver; rather than depend on the exact record layout, the pool is decoded and
    /// anything that looks like a module file name is taken, in order, without duplicates.
    /// </summary>
    private static List<string> ReadDriverNames(Stream stream)
    {
        if (stream.Length < HeaderSize + 0x40)
        {
            return [];
        }

        var triage = new byte[0x40];
        stream.Position = HeaderSize;
        stream.ReadExactly(triage);
        var poolOffset = BinaryPrimitives.ReadUInt32LittleEndian(triage.AsSpan(0x38));
        var poolSize = BinaryPrimitives.ReadUInt32LittleEndian(triage.AsSpan(0x3C));

        // A damaged or truncated file can hold anything here; only trust values that fit inside the file.
        if (poolOffset < HeaderSize || poolSize == 0 || poolSize > 4 * 1024 * 1024 || poolOffset + (long)poolSize > stream.Length)
        {
            return [];
        }

        var pool = new byte[poolSize & ~1u];
        stream.Position = poolOffset;
        stream.ReadExactly(pool);
        var text = Encoding.Unicode.GetString(pool);

        return ModuleName().Matches(text)
            .Select(m => m.Value)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    [GeneratedRegex(@"[A-Za-z0-9_\-\.]+\.(sys|dll|exe)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ModuleName();
}
