using System.IO.Compression;
using DotnetPackaging.Msix.Core.Compression;
using Xunit;
using Zafiro.DivineBytes;

namespace MsixPackaging.Tests;

public class CompressionTests
{
    private const int BlockSize = 64 * 1024;

    [Fact]
    public async Task Compression_blocks_split_the_content_in_64_KiB_blocks_and_a_terminator()
    {
        var content = Content(BlockSize * 2 + 1000);

        var blocks = await ByteSource.FromBytes(content).CompressionBlocks();

        Assert.Equal(new[] { BlockSize, BlockSize, 1000, 0 }, blocks.Select(block => block.OriginalData.Length));
        Assert.Equal(content, blocks.SelectMany(block => block.OriginalData));
    }

    [Fact]
    public async Task Compression_blocks_inflate_to_the_original_content()
    {
        var content = Content(BlockSize * 3 + 17);

        var blocks = await ByteSource.FromBytes(content).CompressionBlocks();

        Assert.Equal(content, await Inflate(blocks.SelectMany(block => block.CompressedData).ToArray()));
    }

    // Windows inflates and checks the blocks separately when it installs a package
    [Fact]
    public async Task Each_compression_block_inflates_without_the_previous_ones()
    {
        var blocks = await ByteSource.FromBytes(new byte[BlockSize * 3]).CompressionBlocks();

        foreach (var block in blocks)
        {
            Assert.Equal(block.OriginalData, await Inflate([..block.CompressedData, 0x03, 0x00]));
        }
    }

    [Fact]
    public async Task Compression_blocks_do_not_depend_on_how_the_source_is_chunked()
    {
        var content = Content(BlockSize * 2 + 4321);
        var oddlyChunked = ByteSource.FromBytes(content).Rechunk(1000);

        var expected = await ByteSource.FromBytes(content).CompressionBlocks();
        var actual = await oddlyChunked.CompressionBlocks();

        Assert.Equal(expected.Select(block => block.CompressedData), actual.Select(block => block.CompressedData));
    }

    private static byte[] Content(int length)
    {
        var random = new Random(1234);
        var bytes = new byte[length];
        for (var i = 0; i < length; i++)
        {
            bytes[i] = (byte)(i % 7 == 0 ? random.Next(256) : i % 251);
        }

        return bytes;
    }

    private static async Task<byte[]> Inflate(byte[] compressed)
    {
        await using var deflate = new DeflateStream(new MemoryStream(compressed), CompressionMode.Decompress);
        using var output = new MemoryStream();
        await deflate.CopyToAsync(output);
        return output.ToArray();
    }
}
