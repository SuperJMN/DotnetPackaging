namespace DotnetPackaging.Msix.Core.Compression;

internal static class Compressor
{
    private const int BlockSize = 64 * 1024;

    // An empty final block, which ends the deflate stream that the blocks make up together
    private static readonly byte[] StreamEnd = [0x03, 0x00];

    /// <summary>
    /// Splits the source into 64KB blocks and compresses each one on its own: Windows reads and checks the blocks
    /// separately, so it rejects a package as corrupt when a block refers to the data of a previous one.
    /// Each block ends in a flush (as Z_FULL_FLUSH does in the MSIX SDK), so together they are a single valid deflate
    /// stream that can be decompressed end-to-end. A final block with empty OriginalData holds the stream terminator.
    /// </summary>
    public static async Task<List<MsixBlock>> CompressionBlocks(this IByteSource source, CancellationToken cancellationToken = default)
    {
        var blocks = new List<MsixBlock>();

        await foreach (var chunk in source.Rechunk(BlockSize).Chunks.WithCancellation(cancellationToken))
        {
            blocks.Add(new MsixBlock
            {
                OriginalData = chunk.ToArray(),
                CompressedData = CompressAlone(chunk.Span),
            });
        }

        blocks.Add(new MsixBlock
        {
            OriginalData = Array.Empty<byte>(),
            CompressedData = StreamEnd,
        });

        return blocks;
    }

    private static byte[] CompressAlone(ReadOnlySpan<byte> data)
    {
        using var output = new MemoryStream();
        using var deflate = new DeflateStream(output, CompressionLevel.Optimal, leaveOpen: true);
        deflate.Write(data);
        deflate.Flush();

        // Disposing the stream would end it, so this takes what the flush wrote
        return output.ToArray();
    }
}
