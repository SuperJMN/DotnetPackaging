using System.Buffers.Binary;

namespace DotnetPackaging.Dmg;

/// <summary>
/// Recognises, by their content, the files that macOS has to be able to run: Mach-O programs and scripts with a "#!" line.
/// </summary>
internal static class MacProgram
{
    private const int HeaderLength = 16;
    private const int FileTypeOffset = 12;
    private const uint ExecutableFileType = 2;
    private const uint MachO64 = 0xFEEDFACF;
    private const uint UniversalBinary = 0xCAFEBABE;

    public static bool IsProgram(string path)
    {
        using var stream = File.OpenRead(path);
        var buffer = new byte[HeaderLength];
        var header = buffer.AsSpan(0, stream.ReadAtLeast(buffer, HeaderLength, throwOnEndOfStream: false));

        return header.StartsWith("#!"u8)
               || header.Length == HeaderLength && (IsMachOExecutable(header) || IsUniversalExecutable(header, path));
    }

    private static bool IsMachOExecutable(ReadOnlySpan<byte> header)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(header) == MachO64
               && BinaryPrimitives.ReadUInt32LittleEndian(header[FileTypeOffset..]) == ExecutableFileType;
    }

    // The header of a universal binary does not tell programs from libraries
    private static bool IsUniversalExecutable(ReadOnlySpan<byte> header, string path)
    {
        return BinaryPrimitives.ReadUInt32BigEndian(header) == UniversalBinary
               && !path.EndsWith(".dylib", StringComparison.OrdinalIgnoreCase);
    }
}
