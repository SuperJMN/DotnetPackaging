using System.Security.Cryptography;
using System.Text;
using CSharpFunctionalExtensions;
using Zafiro.Mixins;

namespace DotnetPackaging.Msix.Core;

/// <summary>
/// Class for creating a ZIP file from pre-compressed entries.
/// Implements the bare minimum to write local headers,
/// the central directory, and the end of central directory record.
/// </summary>
internal class MsixBuilder : IAsyncDisposable
{
    private readonly Stream baseStream;
    private readonly Maybe<ILogger> logger;
    private readonly List<MsixEntry> entries = new List<MsixEntry>();
    private readonly List<long> localHeaderOffsets = new List<long>();
    private bool finished = false;

    public MsixBuilder(Stream stream, Maybe<ILogger> logger)
    {
        this.logger = logger.Map(l => l.ForContext("Module", "MSIX"));
        baseStream = stream ?? throw new ArgumentNullException(nameof(stream));
    }

    /// <summary>
    /// Adds a new pre-compressed entry to the ZIP.
    /// </summary>
    /// <param name="entry">The entry with all its metadata.</param>
    public async Task PutNextEntry(MsixEntry entry)
    {
        if (finished)
            throw new InvalidOperationException("ZIP has already been finalized.");

        if (entry == null)
            throw new ArgumentNullException(nameof(entry));

        // Record the current offset where the local header will be written
        long localHeaderOffset = baseStream.Position;
        localHeaderOffsets.Add(localHeaderOffset);
        entry.LocalHeaderOffset = localHeaderOffset;

        if (entry.SizesInLocalHeader)
        {
            using var content = new MemoryStream();
            await WriteContent(entry, content);
            WriteLocalFileHeader(entry);
            content.WriteTo(baseStream);
        }
        else
        {
            WriteLocalFileHeader(entry);
            await WriteContent(entry, baseStream);
            WriteDataDescriptor(entry);
        }

        //// Add the entry for the central directory
        entries.Add(entry);
    }

    private async Task WriteContent(MsixEntry entry, Stream target)
    {
        logger.Debug("Dumping data for {Entry}", entry);
        var initialPosition = target.Position;
        var writeResult = await entry.Compressed.WriteTo(target);
        if (writeResult.IsFailure)
        {
            throw new InvalidOperationException($"Error while writing entry {entry.FullPath}: {writeResult.Error}");
        }

        entry.CompressedSize = target.Position - initialPosition;

        if (entry.PendingMetadata.HasValue)
        {
            var metadata = await entry.PendingMetadata.Value;
            if (metadata.IsFailure)
            {
                throw new InvalidOperationException($"Error while measuring entry {entry.FullPath}: {metadata.Error}");
            }

            entry.UncompressedSize = metadata.Value.UncompressedSize;
            entry.Crc32 = metadata.Value.Crc32;
        }
    }

    // Entries whose sizes follow the content are read as Zip64 ones; the others need no more than ZIP 2.0
    private static short VersionNeeded(MsixEntry entry) => (short)(entry.SizesInLocalHeader ? 20 : 45);

    private static short Flags(MsixEntry entry) => (short)(entry.SizesInLocalHeader ? 0 : 8);

    private void WriteLocalFileHeader(MsixEntry entry)
    {
        using (var writer = new BinaryWriter(baseStream, Encoding.UTF8, leaveOpen: true))
        {
            // Signature
            writer.Write(0x04034b50);
            // Version
            writer.Write(VersionNeeded(entry));
            // Flags: bit 3 announces a Data Descriptor
            writer.Write(Flags(entry));
            // Compression method
            short compressionMethod = (short)(entry.CompressionLevel == CompressionLevel.Optimal ? 8 : 0);
            writer.Write(compressionMethod);
            // Date/time
            int dosTime = GetDosTime(entry.ModificationTime);
            writer.Write(dosTime);
            // CRC-32, compressed size and uncompressed size: 0 when the Data Descriptor specifies them
            writer.Write(entry.SizesInLocalHeader ? entry.Crc32 : 0);
            writer.Write(entry.SizesInLocalHeader ? (uint)entry.CompressedSize : 0);
            writer.Write(entry.SizesInLocalHeader ? (uint)entry.UncompressedSize : 0);
            // Name
            byte[] nameBytes = Encoding.UTF8.GetBytes(entry.PartName);
            writer.Write((short)nameBytes.Length);

            // Extra field for Zip64
            writer.Write((short)0); // No extra field, but still using Zip64 features elsewhere

            // File name
            writer.Write(nameBytes);
        }
    }

    private void WriteDataDescriptor(MsixEntry entry)
    {
        using (var writer = new BinaryWriter(baseStream, Encoding.UTF8, leaveOpen: true))
        {
            // Data Descriptor signature
            writer.Write(0x08074b50);
            // CRC-32
            writer.Write(entry.Crc32);

            // IMPORTANT: Write 8 bytes for each size (Zip64 format)
            writer.Write(entry.CompressedSize);
            writer.Write(entry.UncompressedSize);
        }
    }

    /// <summary>
    /// Digests the package as it is so far: its local entries, and the central directory it would end with
    /// if nothing else were added.
    /// </summary>
    public (byte[] Payload, byte[] CentralDirectory) Digest()
    {
        var end = baseStream.Position;
        baseStream.Position = 0;
        var payload = SHA256.HashData(baseStream);
        baseStream.Position = end;

        using var centralDirectory = new MemoryStream();
        WriteCentralDirectory(centralDirectory, end);
        return (payload, SHA256.HashData(centralDirectory.ToArray()));
    }

    /// <param name="target">The stream to write to.</param>
    /// <param name="centralDirStart">The offset of the central directory in the package.</param>
    private void WriteCentralDirectory(Stream target, long centralDirStart)
    {
        long targetStart = target.Position;
        using (var writer = new BinaryWriter(target, Encoding.UTF8, leaveOpen: true))
        {
            for (int i = 0; i < entries.Count; i++)
            {
                MsixEntry entry = entries[i];
                long localHeaderOffset = localHeaderOffsets[i];
                byte[] nameBytes = Encoding.UTF8.GetBytes(entry.PartName);

                // Central header signature: 0x02014b50
                writer.Write(0x02014b50);
                writer.Write((short)45); // Version made by
                writer.Write(VersionNeeded(entry));
                writer.Write(Flags(entry));
                short compressionMethod = (short)(entry.CompressionLevel == CompressionLevel.Optimal ? 8 : 0);
                writer.Write(compressionMethod);
                int dosTime = GetDosTime(entry.ModificationTime);
                writer.Write((int)dosTime);
                writer.Write(entry.Crc32);

                // Windows recomputes the digest of a signed package's directory with plain 32-bit fields
                // wherever they fit, so an unneeded Zip64 field makes the signature fail to verify.
                var needsZip64 = NeedsZip64(entry, localHeaderOffset);
                if (needsZip64)
                {
                    writer.Write(0xFFFFFFFF); // Compressed size
                    writer.Write(0xFFFFFFFF); // Uncompressed size
                }
                else
                {
                    writer.Write((uint)entry.CompressedSize);
                    writer.Write((uint)entry.UncompressedSize);
                }

                writer.Write((short)nameBytes.Length);
                writer.Write((short)(needsZip64 ? 28 : 0)); // Extra field size
                writer.Write((short)0); // Comment length
                writer.Write((short)0); // Disk number
                writer.Write((short)0); // Internal attributes
                writer.Write((int)0);   // External attributes

                writer.Write(needsZip64 ? 0xFFFFFFFF : (uint)localHeaderOffset);

                writer.Write(nameBytes);

                if (needsZip64)
                {
                    WriteCentralDirectoryExtraField(entry, writer, localHeaderOffset);
                }
            }

            long centralDirSize = target.Position - targetStart;

            // Packages always end with the Zip64 records, whatever their size
            WriteZip64EndOfCentralDirectoryRecord(target, centralDirStart, centralDirSize, entries.Count);
            WriteZip64EndOfCentralDirectoryLocator(target, centralDirStart + centralDirSize);
            WriteEndOfCentralDirectory(target);
        }
    }

    private static bool NeedsZip64(MsixEntry entry, long localHeaderOffset) =>
        entry.CompressedSize >= uint.MaxValue || entry.UncompressedSize >= uint.MaxValue || localHeaderOffset >= uint.MaxValue;

    private void WriteCentralDirectoryExtraField(MsixEntry entry, BinaryWriter writer, long localHeaderOffset)
    {
        // For files requiring Zip64
        ushort headerId = 0x0001; // Extra field ID for Zip64
        ushort dataSize = 24;

        writer.Write(headerId);
        writer.Write(dataSize);

        writer.Write(entry.UncompressedSize);
        writer.Write(entry.CompressedSize);
        writer.Write(localHeaderOffset);
    }

    private void WriteZip64EndOfCentralDirectoryRecord(Stream target, long centralDirStart, long centralDirSize, int entryCount)
    {
        using (var writer = new BinaryWriter(target, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(0x06064b50); // Zip64 EOCD Record signature
            writer.Write((ulong)44);  // Record size
            writer.Write((ushort)45); // Version made by
            writer.Write((ushort)45); // Version needed to extract
            writer.Write((uint)0);    // Disk number
            writer.Write((uint)0);    // Disk with central dir start
            writer.Write((ulong)entryCount);
            writer.Write((ulong)entryCount);
            writer.Write((ulong)centralDirSize);
            writer.Write((ulong)centralDirStart);
        }
    }

    private void WriteZip64EndOfCentralDirectoryLocator(Stream target, long zip64EOCDPos)
    {
        using (var writer = new BinaryWriter(target, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(0x07064b50); // Zip64 EOCD Locator signature
            writer.Write((uint)0);    // Disk with EOCD
            writer.Write((ulong)zip64EOCDPos);
            writer.Write((uint)1);    // Total disks
        }
    }

    private void WriteEndOfCentralDirectory(Stream target)
    {
        using (var writer = new BinaryWriter(target, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(0x06054b50); // EOCD signature

            writer.Write((ushort)0);      // Disk number
            writer.Write((ushort)0);      // Disk with central dir
            writer.Write((ushort)0xFFFF); // Entries on this disk
            writer.Write((ushort)0xFFFF); // Total entries
            writer.Write(0xFFFFFFFF);     // Central dir size
            writer.Write(0xFFFFFFFF);     // Offset of start
            writer.Write((ushort)0); // Comment length
        }
    }

    /// <summary>
    /// Finalizes the ZIP by writing the central directory.
    /// </summary>
    public Task Finish()
    {
        if (!finished)
        {
            WriteCentralDirectory(baseStream, baseStream.Position);
            finished = true;
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Converts a DateTime to DOS format (packed into an int).
    /// </summary>
    private int GetDosTime(DateTime dt)
    {
        int dosTime = ((dt.Second / 2) & 0x1F)
                      | ((dt.Minute & 0x3F) << 5)
                      | ((dt.Hour & 0x1F) << 11);
        int dosDate = (dt.Day & 0x1F)
                      | ((dt.Month & 0x0F) << 5)
                      | (((dt.Year - 1980) & 0x7F) << 9);
        return (dosDate << 16) | dosTime;
    }

    public async ValueTask DisposeAsync()
    {
        if (!finished)
        {
            await Finish();
        }

        GC.SuppressFinalize(this);
    }
}
