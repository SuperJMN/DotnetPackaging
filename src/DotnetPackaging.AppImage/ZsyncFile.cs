using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using DotnetPackaging.AppImage.Core;
using Zafiro.DivineBytes;

namespace DotnetPackaging.AppImage;

/// <summary>
/// The .zsync control file of an AppImage, which update tools download to fetch only the blocks of a new version that
/// they do not have yet.
/// </summary>
public static class ZsyncFile
{
    private const string Version = "0.6.2";

    /// <summary>
    /// Describes <paramref name="appImage"/> as zsyncmake 0.6.2 does when it reads it from standard input with
    /// <c>-f fileName -u fileName</c>: <c>Filename</c> and <c>URL</c> are the file name, so update tools look for the
    /// AppImage beside the .zsync file, and there is no <c>MTime</c>. The AppImage is read once, or twice when its
    /// length is unknown.
    /// </summary>
    /// <param name="appImage">The AppImage exactly as it is published, usually the file already written.</param>
    /// <param name="fileName">The name the AppImage is published under, without directories.</param>
    public static async Task<Result<IByteSource>> Create(IByteSource appImage, string fileName)
    {
        ArgumentNullException.ThrowIfNull(appImage);

        return await CheckFileName(fileName)
            .Bind(name => LengthOf(appImage)
                .Bind(length => Checksums(appImage, ZsyncLayout.For(length)))
                .Map(checksums => (IByteSource)ByteSource.FromBytes(Document(name, checksums))));
    }

    private static Result<string> CheckFileName(string fileName)
    {
        return Result.Success(fileName ?? string.Empty)
            .Ensure(name => !string.IsNullOrWhiteSpace(name), "The .zsync file needs the name of the AppImage")
            .Ensure(name => !name.Any(char.IsControl), $"The AppImage name '{fileName}' contains control characters")
            .Ensure(name => name.IndexOfAny(['/', '\\']) < 0, $"'{fileName}' is a path: the .zsync file needs only the name of the AppImage");
    }

    private static async Task<Result<long>> LengthOf(IByteSource source)
    {
        if (source.Length.HasValue)
        {
            return source.Length.Value;
        }

        return await Read(source, _ => { });
    }

    private static async Task<Result<BlockChecksums>> Checksums(IByteSource source, ZsyncLayout layout)
    {
        using var sha1 = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        var blocks = new BlockWriter(layout);

        var read = await Read(source, chunk =>
        {
            sha1.AppendData(chunk);
            blocks.Append(chunk);
        });

        return read
            .Ensure(length => length == layout.Length,
                length => $"The AppImage changed while its .zsync file was made: it was {layout.Length} bytes long, but {length} bytes were read")
            .Map(_ => new BlockChecksums(layout, sha1.GetHashAndReset(), blocks.Finish()));
    }

    // Reads the source once, giving each chunk to the consumer, and gives the number of bytes read
    private static async Task<Result<long>> Read(IByteSource source, ChunkConsumer consume)
    {
        try
        {
            long total = 0;
            await foreach (var chunk in source.Chunks)
            {
                consume(chunk.Span);
                total += chunk.Length;
            }

            return total;
        }
        catch (Exception exception)
        {
            return Result.Failure<long>($"Could not read the AppImage to make its .zsync file: {exception.Message}");
        }
    }

    private static byte[] Document(string fileName, BlockChecksums checksums)
    {
        var layout = checksums.Layout;
        var header = new StringBuilder()
            .Append(CultureInfo.InvariantCulture, $"zsync: {Version}\n")
            .Append(CultureInfo.InvariantCulture, $"Filename: {fileName}\n")
            .Append(CultureInfo.InvariantCulture, $"Blocksize: {layout.BlockSize}\n")
            .Append(CultureInfo.InvariantCulture, $"Length: {layout.Length}\n")
            .Append(CultureInfo.InvariantCulture, $"Hash-Lengths: {layout.SequenceMatches},{layout.RsumLength},{layout.ChecksumLength}\n")
            .Append(CultureInfo.InvariantCulture, $"URL: {fileName}\n")
            .Append(CultureInfo.InvariantCulture, $"SHA-1: {Convert.ToHexStringLower(checksums.Sha1)}\n")
            .Append('\n')
            .ToString();

        return [.. Encoding.UTF8.GetBytes(header), .. checksums.Blocks];
    }

    private delegate void ChunkConsumer(ReadOnlySpan<byte> chunk);

    private sealed record BlockChecksums(ZsyncLayout Layout, byte[] Sha1, byte[] Blocks);

    /// <summary>
    /// Computes the checksums of each block as zsyncmake writes them: the trailing bytes of the big-endian rolling
    /// checksum and the leading bytes of the MD4 of the block, the last block padded with zeros.
    /// </summary>
    private sealed class BlockWriter(ZsyncLayout layout)
    {
        private readonly byte[] block = new byte[layout.BlockSize];
        private readonly MemoryStream output = new();
        private int filled;

        public void Append(ReadOnlySpan<byte> bytes)
        {
            while (!bytes.IsEmpty)
            {
                var taken = Math.Min(bytes.Length, block.Length - filled);
                bytes[..taken].CopyTo(block.AsSpan(filled));
                filled += taken;
                bytes = bytes[taken..];

                if (filled == block.Length)
                {
                    WriteBlock();
                }
            }
        }

        public byte[] Finish()
        {
            if (filled > 0)
            {
                block.AsSpan(filled).Clear();
                WriteBlock();
            }

            return output.ToArray();
        }

        private void WriteBlock()
        {
            Span<byte> checksums = stackalloc byte[4 + Md4.HashSize];
            WriteRsum(block, checksums);
            Md4.Hash(block, checksums[4..]);

            output.Write(checksums.Slice(4 - layout.RsumLength, layout.RsumLength));
            output.Write(checksums.Slice(4, layout.ChecksumLength));
            filled = 0;
        }

        // zsync's rolling checksum: a is the sum of the bytes and b weighs each byte by its distance to the block end
        private static void WriteRsum(ReadOnlySpan<byte> data, Span<byte> destination)
        {
            ushort a = 0;
            ushort b = 0;
            for (var i = 0; i < data.Length; i++)
            {
                a = unchecked((ushort)(a + data[i]));
                b = unchecked((ushort)(b + (data.Length - i) * data[i]));
            }

            BinaryPrimitives.WriteUInt16BigEndian(destination, a);
            BinaryPrimitives.WriteUInt16BigEndian(destination[2..], b);
        }
    }
}

/// <summary>The block size and checksum lengths zsyncmake 0.6.2 chooses for a file of a given length.</summary>
internal sealed record ZsyncLayout(long Length, int BlockSize, int SequenceMatches, int RsumLength, int ChecksumLength)
{
    public static ZsyncLayout For(long length)
    {
        var blockSize = length < 100_000_000 ? 2048 : 4096;
        var sequenceMatches = length > blockSize ? 2 : 1;
        var blocks = 1 + length / blockSize;

        // The same arithmetic as zsyncmake's make.c, including its integer division: an empty file gives -infinity
        // logarithms, which its clamps and the second checksum bound turn into lengths 2 and 3
        var rsumLength = Math.Ceiling(((Math.Log(length) + Math.Log(blockSize)) / Math.Log(2) - 8.6) / sequenceMatches / 8);
        var checksumLength = Math.Ceiling((20 + (Math.Log(length) + Math.Log(blocks)) / Math.Log(2)) / sequenceMatches / 8);
        var minimumChecksumLength = Math.Truncate((7.9 + (20 + Math.Log(blocks) / Math.Log(2))) / 8);

        return new ZsyncLayout(
            length,
            blockSize,
            sequenceMatches,
            (int)Math.Clamp(rsumLength, 2, 4),
            (int)Math.Max(checksumLength, minimumChecksumLength));
    }
}
