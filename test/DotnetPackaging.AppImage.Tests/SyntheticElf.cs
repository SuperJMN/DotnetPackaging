using System.Buffers.Binary;
using System.Text;
using CSharpFunctionalExtensions;
using DotnetPackaging.AppImage.Core;
using Zafiro.DivineBytes;

namespace DotnetPackaging.AppImage.Tests;

/// <summary>
/// A small little-endian ELF file shaped like an AppImage runtime: a data section placed at a file offset that differs
/// from its address (as in the aarch64 runtime), a section name table and the section header table.
/// </summary>
internal sealed class SyntheticElf
{
    public const int SectionOffset = 0x1000;
    private const long SectionAddress = 0x401000 + 0x10000;
    private const int NamesOffset = 0x2000;
    private const int HeadersOffset = 0x2100;
    private const int Size = 0x2300;
    private const uint ProgBits = 1;
    private const uint StringTable = 3;

    private SyntheticElf(byte[] bytes)
    {
        Bytes = bytes;
    }

    public byte[] Bytes { get; }

    public static SyntheticElf Create(int bits, string sectionName = ".upd_info", int sectionSize = 1024)
    {
        var bytes = new byte[Size];
        Array.Fill(bytes, (byte)0xCC);
        Array.Clear(bytes, SectionOffset, sectionSize);

        var names = Encoding.ASCII.GetBytes($"\0{sectionName}\0.shstrtab\0");
        names.CopyTo(bytes, NamesOffset);
        var shstrtabName = 1 + sectionName.Length + 1;

        WriteIdentification(bytes, bits);
        var headerSize = bits == 64 ? 64 : 40;
        WriteFileHeader(bytes, bits, headerSize);
        WriteSectionHeader(bytes, bits, HeadersOffset + headerSize, 1, ProgBits, SectionAddress, SectionOffset, sectionSize);
        WriteSectionHeader(bytes, bits, HeadersOffset + 2 * headerSize, (uint)shstrtabName, StringTable, 0, NamesOffset, names.Length);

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

    private static void WriteFileHeader(byte[] bytes, int bits, int sectionHeaderSize)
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
            BinaryPrimitives.WriteUInt16LittleEndian(span[60..], 3);
            BinaryPrimitives.WriteUInt16LittleEndian(span[62..], 2);
            return;
        }

        BinaryPrimitives.WriteUInt32LittleEndian(span[32..], HeadersOffset);
        BinaryPrimitives.WriteUInt16LittleEndian(span[40..], 52);
        BinaryPrimitives.WriteUInt16LittleEndian(span[46..], (ushort)sectionHeaderSize);
        BinaryPrimitives.WriteUInt16LittleEndian(span[48..], 3);
        BinaryPrimitives.WriteUInt16LittleEndian(span[50..], 2);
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

/// <summary>A runtime provider that always gives the same runtime bytes, whatever the architecture.</summary>
internal sealed class BytesRuntimeProvider(byte[] runtime) : IRuntimeProvider
{
    public Task<Result<IRuntime>> Create(Architecture architecture)
    {
        return Task.FromResult(Result.Success<IRuntime>(new Runtime(ByteSource.FromBytes(runtime), architecture)));
    }
}
