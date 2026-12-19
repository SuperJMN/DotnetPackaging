using System.Buffers.Binary;
using System.Text;

namespace DotnetPackaging.AppImage.Core;

/// <summary>Finds the sections of a little-endian ELF file, 32 or 64-bit, by their name.</summary>
internal static class ElfSections
{
    private const uint NoBits = 8;

    public static bool HasElfMagic(byte[] bytes) => bytes.AsSpan().StartsWith("\u007fELF"u8);

    /// <summary>The place in the file of the section with the given name.</summary>
    public static Result<ElfSection> Find(byte[] elf, string name)
    {
        return FindOptional(elf, name).Bind(section => section.ToResult($"The ELF file has no {name} section"));
    }

    public static Result<Maybe<ElfSection>> FindOptional(byte[] elf, string name)
    {
        return ReadHeader(elf).Bind(header => FindIn(elf, header, name));
    }

    private static Result<Maybe<ElfSection>> FindIn(byte[] elf, ElfHeader header, string name)
    {
        if (header.SectionCount == 0)
        {
            return Result.Success(Maybe<ElfSection>.None);
        }

        var wanted = Encoding.ASCII.GetBytes(name + "\0");
        return ReadSectionHeader(elf, header, header.NamesIndex)
            .Bind(names => Enumerable.Range(0, header.SectionCount)
                .Select(index => ReadSectionHeader(elf, header, index))
                .Combine()
                // appimagetool's elf.c keeps the last matching header when names repeat.
                .Map(sections => sections.TryLast(section => NameIs(elf, names, section.NameOffset, wanted))))
            .Bind(found => found
                .Map(section => Located(elf, section, name).Map(location => Maybe.From(location)))
                .GetValueOrDefault(() => Result.Success(Maybe<ElfSection>.None)));
    }

    private static Result<ElfSection> Located(byte[] elf, SectionHeader section, string name)
    {
        if (section.Type == NoBits)
        {
            return Result.Failure<ElfSection>($"The {name} section of the ELF file takes no bytes in the file");
        }

        if (section.Offset > (ulong)elf.Length || section.Size > (ulong)elf.Length - section.Offset)
        {
            return Result.Failure<ElfSection>($"The {name} section of the ELF file lies beyond the end of the file");
        }

        return Result.Success(new ElfSection((int)section.Offset, (int)section.Size));
    }

    private static bool NameIs(byte[] elf, SectionHeader names, uint nameOffset, byte[] wanted)
    {
        var start = names.Offset + nameOffset;
        var end = names.Offset + names.Size;
        return nameOffset < names.Size
               && end <= (ulong)elf.Length
               && end - start >= (ulong)wanted.Length
               && elf.AsSpan((int)start, wanted.Length).SequenceEqual(wanted);
    }

    private static Result<ElfHeader> ReadHeader(byte[] bytes)
    {
        var elf = bytes.AsSpan();
        if (elf.Length < 52 || !HasElfMagic(bytes))
        {
            return Result.Failure<ElfHeader>("The file is not an ELF file");
        }

        if (elf[5] != 1)
        {
            return Result.Failure<ElfHeader>("Only little-endian ELF files are supported");
        }

        return elf[4] switch
        {
            1 => Result.Success(new ElfHeader(
                Is64Bit: false,
                SectionHeadersOffset: BinaryPrimitives.ReadUInt32LittleEndian(elf[32..]),
                SectionHeaderSize: BinaryPrimitives.ReadUInt16LittleEndian(elf[46..]),
                SectionCount: BinaryPrimitives.ReadUInt16LittleEndian(elf[48..]),
                NamesIndex: BinaryPrimitives.ReadUInt16LittleEndian(elf[50..]))),
            2 when elf.Length >= 64 => Result.Success(new ElfHeader(
                Is64Bit: true,
                SectionHeadersOffset: BinaryPrimitives.ReadUInt64LittleEndian(elf[40..]),
                SectionHeaderSize: BinaryPrimitives.ReadUInt16LittleEndian(elf[58..]),
                SectionCount: BinaryPrimitives.ReadUInt16LittleEndian(elf[60..]),
                NamesIndex: BinaryPrimitives.ReadUInt16LittleEndian(elf[62..]))),
            _ => Result.Failure<ElfHeader>("The ELF file is neither 32 nor 64-bit"),
        };
    }

    private static Result<SectionHeader> ReadSectionHeader(byte[] elf, ElfHeader header, int index)
    {
        var size = header.Is64Bit ? 64 : 40;
        var start = header.SectionHeadersOffset + (ulong)index * header.SectionHeaderSize;
        if (header.SectionHeaderSize < size
            || index >= header.SectionCount
            || header.SectionHeadersOffset > (ulong)elf.Length
            || start > (ulong)elf.Length - (ulong)size)
        {
            return Result.Failure<SectionHeader>("The section headers of the ELF file are malformed");
        }

        var entry = elf.AsSpan((int)start, size);
        return header.Is64Bit
            ? new SectionHeader(
                NameOffset: BinaryPrimitives.ReadUInt32LittleEndian(entry),
                Type: BinaryPrimitives.ReadUInt32LittleEndian(entry[4..]),
                Offset: BinaryPrimitives.ReadUInt64LittleEndian(entry[24..]),
                Size: BinaryPrimitives.ReadUInt64LittleEndian(entry[32..]))
            : new SectionHeader(
                NameOffset: BinaryPrimitives.ReadUInt32LittleEndian(entry),
                Type: BinaryPrimitives.ReadUInt32LittleEndian(entry[4..]),
                Offset: BinaryPrimitives.ReadUInt32LittleEndian(entry[16..]),
                Size: BinaryPrimitives.ReadUInt32LittleEndian(entry[20..]));
    }

    private sealed record ElfHeader(bool Is64Bit, ulong SectionHeadersOffset, ushort SectionHeaderSize, ushort SectionCount, ushort NamesIndex);

    private sealed record SectionHeader(uint NameOffset, uint Type, ulong Offset, ulong Size);
}

/// <summary>Where the bytes of an ELF section are in the file.</summary>
internal sealed record ElfSection(int Offset, int Size);
