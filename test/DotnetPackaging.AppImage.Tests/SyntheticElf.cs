using System.Buffers.Binary;
using System.Text;

namespace DotnetPackaging.AppImage.Tests;

/// <summary>
/// A small little-endian ELF file with data sections whose file offsets differ from their addresses
/// (as in the aarch64 runtime), a section name table and the section header table.
/// </summary>
internal sealed class SyntheticElf
{
    public const int SectionOffset = 0x1000;
    private const long SectionAddress = 0x401000 + 0x10000;
    private const int NamesOffset = 0x6000;
    private const int HeadersOffset = 0x6100;
    private const int Size = 0x6300;
    private const uint ProgBits = 1;
    private const uint StringTable = 3;

    private SyntheticElf(byte[] bytes)
    {
        Bytes = bytes;
    }

    public byte[] Bytes { get; }

    public static SyntheticElf Create(int bits, string sectionName = ".upd_info", int sectionSize = 1024)
    {
        return WithSections(bits, (sectionName, SectionOffset, sectionSize));
    }

    public static SyntheticElf WithSections(int bits, params (string Name, int Offset, int Size)[] sections)
    {
        var bytes = new byte[Size];
        for (var index = 64; index < NamesOffset; index++)
        {
            bytes[index] = (byte)(index % 251);
        }

        WriteIdentification(bytes, bits);
        var headerSize = bits == 64 ? 64 : 40;
        WriteFileHeader(bytes, bits, headerSize, (ushort)(sections.Length + 2));
        var names = "\0";
        var header = HeadersOffset + headerSize;
        foreach (var (name, offset, size) in sections)
        {
            Array.Clear(bytes, offset, size);
            WriteSectionHeader(bytes, bits, header, (uint)names.Length, ProgBits, SectionAddress + offset - SectionOffset, offset, size);
            header += headerSize;
            names += name + "\0";
        }

        var table = Encoding.ASCII.GetBytes(names + ".shstrtab\0");
        table.CopyTo(bytes, NamesOffset);
        WriteSectionHeader(bytes, bits, header, (uint)names.Length, StringTable, 0, NamesOffset, table.Length);

        return new SyntheticElf(bytes);
    }

    // The same file with the section starting with the given bytes
    public byte[] WithSectionStartingWith(byte[] content)
    {
        var copy = (byte[])Bytes.Clone();
        content.CopyTo(copy, SectionOffset);
        return copy;
    }

    private static void WriteIdentification(byte[] bytes, int bits)
    {
        bytes.AsSpan(0, 16).Clear();
        bytes[0] = 0x7F;
        bytes[1] = (byte)'E';
        bytes[2] = (byte)'L';
        bytes[3] = (byte)'F';
        bytes[4] = bits == 64 ? (byte)2 : (byte)1;
        bytes[5] = 1;
        bytes[6] = 1;
    }

    private static void WriteFileHeader(byte[] bytes, int bits, int sectionHeaderSize, ushort count)
    {
        var span = bytes.AsSpan();
        BinaryPrimitives.WriteUInt16LittleEndian(span[16..], 2);
        BinaryPrimitives.WriteUInt16LittleEndian(span[18..], bits == 64 ? (ushort)0x3E : (ushort)0x03);
        BinaryPrimitives.WriteUInt32LittleEndian(span[20..], 1);

        if (bits == 64)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(span[40..], HeadersOffset);
            BinaryPrimitives.WriteUInt16LittleEndian(span[52..], 64);
            BinaryPrimitives.WriteUInt16LittleEndian(span[58..], (ushort)sectionHeaderSize);
            BinaryPrimitives.WriteUInt16LittleEndian(span[60..], count);
            BinaryPrimitives.WriteUInt16LittleEndian(span[62..], (ushort)(count - 1));
            return;
        }

        BinaryPrimitives.WriteUInt32LittleEndian(span[32..], HeadersOffset);
        BinaryPrimitives.WriteUInt16LittleEndian(span[40..], 52);
        BinaryPrimitives.WriteUInt16LittleEndian(span[46..], (ushort)sectionHeaderSize);
        BinaryPrimitives.WriteUInt16LittleEndian(span[48..], count);
        BinaryPrimitives.WriteUInt16LittleEndian(span[50..], (ushort)(count - 1));
    }

    private static void WriteSectionHeader(byte[] bytes, int bits, int at, uint name, uint type, long address, long offset, long size)
    {
        var span = bytes.AsSpan(at, bits == 64 ? 64 : 40);
        span.Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(span, name);
        BinaryPrimitives.WriteUInt32LittleEndian(span[4..], type);

        if (bits == 64)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(span[16..], (ulong)address);
            BinaryPrimitives.WriteUInt64LittleEndian(span[24..], (ulong)offset);
            BinaryPrimitives.WriteUInt64LittleEndian(span[32..], (ulong)size);
            return;
        }

        BinaryPrimitives.WriteUInt32LittleEndian(span[12..], (uint)address);
        BinaryPrimitives.WriteUInt32LittleEndian(span[16..], (uint)offset);
        BinaryPrimitives.WriteUInt32LittleEndian(span[20..], (uint)size);
    }
}
