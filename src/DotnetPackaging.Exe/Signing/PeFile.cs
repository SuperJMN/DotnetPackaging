using System.Buffers.Binary;
using System.Security.Cryptography;
using CSharpFunctionalExtensions;

namespace DotnetPackaging.Exe.Signing;

internal readonly record struct PeSection(int PointerToRawData, int SizeOfRawData);

internal sealed class PeFile
{
    public int PeHeaderOffset { get; }
    public bool IsPe32Plus { get; }
    public int SizeOfHeaders { get; }
    public int ChecksumOffset { get; }
    public int CertTableDirEntryOffset { get; }
    public int CertTableDataOffset { get; }
    public int CertTableDataSize { get; }
    public IReadOnlyList<PeSection> Sections { get; }

    public bool HasSignature => CertTableDataOffset > 0 && CertTableDataSize > 0;

    private PeFile(
        int peHeaderOffset,
        bool isPe32Plus,
        int sizeOfHeaders,
        int checksumOffset,
        int certTableDirEntryOffset,
        int certTableDataOffset,
        int certTableDataSize,
        IReadOnlyList<PeSection> sections)
    {
        PeHeaderOffset = peHeaderOffset;
        IsPe32Plus = isPe32Plus;
        SizeOfHeaders = sizeOfHeaders;
        ChecksumOffset = checksumOffset;
        CertTableDirEntryOffset = certTableDirEntryOffset;
        CertTableDataOffset = certTableDataOffset;
        CertTableDataSize = certTableDataSize;
        Sections = sections;
    }

    public static Result<PeFile> Parse(ReadOnlySpan<byte> data)
    {
        if (data.Length < 64)
            return Result.Failure<PeFile>("File too small to be a valid PE");

        if (data[0] != 0x4D || data[1] != 0x5A)
            return Result.Failure<PeFile>("Not a valid PE file: missing MZ signature");

        int peOffset = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(0x3C));
        if (peOffset < 0 || peOffset + 24 > data.Length)
            return Result.Failure<PeFile>("Invalid PE header offset");

        if (data[peOffset] != 0x50 || data[peOffset + 1] != 0x45 ||
            data[peOffset + 2] != 0x00 || data[peOffset + 3] != 0x00)
            return Result.Failure<PeFile>("Not a valid PE file: missing PE\\0\\0 signature");

        ushort numberOfSections = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(peOffset + 6));
        ushort sizeOfOptionalHeader = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(peOffset + 20));

        int optionalHeaderOffset = peOffset + 24;
        if (optionalHeaderOffset + 2 > data.Length)
            return Result.Failure<PeFile>("Invalid Optional Header");

        ushort magic = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(optionalHeaderOffset));
        bool isPe32Plus = magic == 0x20B;

        if (magic != 0x10B && magic != 0x20B)
            return Result.Failure<PeFile>($"Unsupported PE format (magic=0x{magic:X4})");

        int sizeOfHeadersOffset = optionalHeaderOffset + 60;
        int checksumOffset = optionalHeaderOffset + 64;
        int numberOfRvaAndSizesOffset = optionalHeaderOffset + (isPe32Plus ? 108 : 92);

        // Data directory offset differs between PE32 and PE32+
        int dataDirectoryOffset = optionalHeaderOffset + (isPe32Plus ? 112 : 96);

        // Certificate Table is the 5th data directory entry (index 4)
        int certTableDirEntryOffset = dataDirectoryOffset + 4 * 8;

        if (certTableDirEntryOffset + 8 > data.Length)
            return Result.Failure<PeFile>("PE file too small: missing Certificate Table directory entry");

        uint numberOfRvaAndSizes = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(numberOfRvaAndSizesOffset));
        if (numberOfRvaAndSizes < 5)
            return Result.Failure<PeFile>("PE file does not include a Certificate Table data directory entry");

        int sizeOfHeaders = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(sizeOfHeadersOffset));
        int certTableDataOffset = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(certTableDirEntryOffset));
        int certTableDataSize = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(certTableDirEntryOffset + 4));

        if (certTableDataOffset < 0 || certTableDataSize < 0)
            return Result.Failure<PeFile>("Invalid PE Certificate Table directory entry");

        if (certTableDataOffset > 0 && certTableDataSize > 0 && certTableDataOffset > data.Length)
            return Result.Failure<PeFile>("PE Certificate Table offset points past end of file");

        var sections = new List<PeSection>(numberOfSections);
        int sectionTableOffset = optionalHeaderOffset + sizeOfOptionalHeader;
        if (sizeOfOptionalHeader > 0 && sectionTableOffset + numberOfSections * 40 <= data.Length)
        {
            for (int i = 0; i < numberOfSections; i++)
            {
                int entryOffset = sectionTableOffset + i * 40;
                int sizeOfRawData = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(entryOffset + 16));
                int pointerToRawData = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(entryOffset + 20));
                if (sizeOfRawData > 0 && pointerToRawData >= 0)
                {
                    sections.Add(new PeSection(pointerToRawData, sizeOfRawData));
                }
            }
        }

        return new PeFile(
            peOffset,
            isPe32Plus,
            sizeOfHeaders,
            checksumOffset,
            certTableDirEntryOffset,
            certTableDataOffset,
            certTableDataSize,
            sections);
    }

    public static bool IsPeFile(ReadOnlySpan<byte> data)
    {
        if (data.Length < 64) return false;
        if (data[0] != 0x4D || data[1] != 0x5A) return false;
        int peOffset = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(0x3C));
        if (peOffset < 0 || peOffset + 4 > data.Length) return false;
        return data[peOffset] == 0x50 && data[peOffset + 1] == 0x45 &&
               data[peOffset + 2] == 0x00 && data[peOffset + 3] == 0x00;
    }

    public static bool IsSigned(ReadOnlySpan<byte> data)
    {
        return Parse(data).Match(pe => pe.HasSignature, _ => false);
    }

    public byte[] ComputeAuthenticodeHash(ReadOnlySpan<byte> data)
    {
        // Microsoft Authenticode PE Image Hash specification:
        // 1. Headers from 0 to SizeOfHeaders, omitting Checksum (4 bytes) and Certificate Table entry (8 bytes)
        // 2. Sections ordered by PointerToRawData ascending (skipping sections with SizeOfRawData == 0)
        // 3. Remaining trailing data (overlay) up to the start of the Certificate Table (or EOF if unsigned)
        int fileEnd = HasSignature ? CertTableDataOffset : data.Length;
        int region3Start = CertTableDirEntryOffset + 8;

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        // Region 1: [0, ChecksumOffset)
        hash.AppendData(data.Slice(0, ChecksumOffset));

        // Region 2: [ChecksumOffset + 4, CertTableDirEntryOffset)
        hash.AppendData(data.Slice(ChecksumOffset + 4, CertTableDirEntryOffset - (ChecksumOffset + 4)));

        bool hasValidHeadersAndSections = SizeOfHeaders >= region3Start && SizeOfHeaders <= fileEnd;
        if (hasValidHeadersAndSections)
        {
            // Region 3: [CertTableDirEntryOffset + 8, SizeOfHeaders)
            hash.AppendData(data.Slice(region3Start, SizeOfHeaders - region3Start));

            int sumOfBytesHashed = SizeOfHeaders;

            foreach (var section in Sections.OrderBy(s => s.PointerToRawData))
            {
                if (section.PointerToRawData + section.SizeOfRawData <= fileEnd)
                {
                    hash.AppendData(data.Slice(section.PointerToRawData, section.SizeOfRawData));
                    sumOfBytesHashed += section.SizeOfRawData;
                }
            }

            // Extra data (overlay: e.g. single-file bundle, appended installer payload, 8-byte alignment padding)
            if (fileEnd > sumOfBytesHashed)
            {
                hash.AppendData(data.Slice(sumOfBytesHashed, fileEnd - sumOfBytesHashed));
            }
        }
        else if (fileEnd > region3Start)
        {
            // Fallback for minimal synthetic PEs that omit SizeOfHeaders
            hash.AppendData(data.Slice(region3Start, fileEnd - region3Start));
        }

        return hash.GetHashAndReset();
    }
}
