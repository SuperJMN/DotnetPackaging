namespace DotnetPackaging.Msix.Core.Compression;

internal static class Compressor
{
    private const int BlockSize = 64 * 1024;

    /// <summary>
    /// Splits the source into 64KB blocks and compresses them using a single
    /// DeflateStream with Flush() (Z_SYNC_FLUSH) between blocks, matching the
    /// MSIX SDK's approach (Z_FULL_FLUSH). The result is a single valid deflate
    /// stream that can be decompressed end-to-end. A final block with empty
    /// OriginalData is added for the stream terminator (Z_FINISH).
    /// </summary>
    public static async Task<List<MsixBlock>> CompressionBlocks(this IByteSource source, CancellationToken cancellationToken = default)
    {
        var blocks = new List<MsixBlock>();
        using var output = new MemoryStream();

        await using (var deflate = new DeflateStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            await foreach (var chunk in source.Rechunk(BlockSize).Chunks.WithCancellation(cancellationToken))
            {
                deflate.Write(chunk.Span);
                deflate.Flush();

                blocks.Add(new MsixBlock
                {
                    OriginalData = chunk.ToArray(),
                    CompressedData = TakeWritten(output),
                });
            }
        }

        if (output.Length > 0)
        {
            blocks.Add(new MsixBlock
            {
                OriginalData = Array.Empty<byte>(),
                CompressedData = TakeWritten(output),
            });
        }

        return blocks;
    }

    private static byte[] TakeWritten(MemoryStream output)
    {
        var written = output.ToArray();
        output.SetLength(0);
        return written;
    }
}
