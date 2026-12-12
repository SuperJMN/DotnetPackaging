using CSharpFunctionalExtensions;

namespace DotnetPackaging.Msix.Core;

internal class MsixEntry
{
    public required string FullPath { get; init; }
    public required CompressionLevel CompressionLevel { get; init; }
    public required IByteSource Original { get; init; }
    public required IByteSource Compressed { get; init; }
    public DateTime ModificationTime { get; set; } = DateTime.Now;
    public long CompressedSize { get; set; }
    public long UncompressedSize { get; set; }
    public uint Crc32 { get; set; }
    public long LocalHeaderOffset { get; set; }

    /// <summary>
    /// The size and CRC-32 of <see cref="Original"/>, known once <see cref="Compressed"/> has been read,
    /// for entries whose metadata is measured while they are written. None when it is set beforehand.
    /// </summary>
    public Maybe<Task<Result<MsixEntryMetadata>>> PendingMetadata { get; init; }

    public override string ToString()
    {
        return FullPath;
    }
}

internal sealed record MsixEntryMetadata(long UncompressedSize, uint Crc32);
