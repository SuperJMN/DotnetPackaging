using CSharpFunctionalExtensions;

namespace DotnetPackaging.Msix.Core;

internal static class MsixEntryFactory
{
    public static MsixEntry Compress(string entryName, IByteSource data, bool sizesInLocalHeader = false)
    {
        var compressionLevel = CompressionLevel.Optimal;

        var compressed = data
            .Count(out var uncompressedSize)
            .Crc32(out var crc32)
            .Compressed(compressionLevel);

        var msixEntry = new MsixEntry
        {
            Original = data,
            Compressed = compressed,
            FullPath = entryName,
            CompressionLevel = compressionLevel,
            SizesInLocalHeader = sizesInLocalHeader,
            PendingMetadata = Maybe<Task<Result<MsixEntryMetadata>>>.From(uncompressedSize.Bind(size => crc32.Map(crc => new MsixEntryMetadata(size, crc)))),
        };

        return msixEntry;
    }
}
