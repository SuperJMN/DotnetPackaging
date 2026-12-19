using System.Security.Cryptography;

namespace DotnetPackaging.AppImage.Core;

/// <summary>Embeds appimagetool's type 2 checksum in the private copy of the runtime.</summary>
internal static class AppImageDigest
{
    private const int BlockSize = 4096;

    public static Result Embed(byte[] runtime, byte[] squashFs)
    {
        // A custom provider may supply an opaque stub or a runtime without a digest slot.
        if (!ElfSections.HasElfMagic(runtime))
        {
            return Result.Success();
        }

        return ElfSections.FindOptional(runtime, ".digest_md5")
            .Bind(slot => slot.Map(digest => Embed(runtime, squashFs, digest)).GetValueOrDefault(Result.Success));
    }

    private static Result Embed(byte[] runtime, byte[] squashFs, ElfSection digest)
    {
        if (digest.Offset == 0 || digest.Size < MD5.HashSizeInBytes)
        {
            return Result.Failure("The AppImage runtime needs a writable .digest_md5 section of at least 16 bytes");
        }

        var sections = from signature in ElfSections.FindOptional(runtime, ".sha256_sig")
                       from key in ElfSections.FindOptional(runtime, ".sig_key")
                       select new[] { Maybe.From(digest), signature, key }.Choose().ToArray();

        return sections.Bind(skipped => Result.Try(() => Compute(runtime, squashFs, skipped).CopyTo(runtime, digest.Offset)));
    }

    // Match AppImage/appimagetool src/digest.c (11d54c9). It hashes a whole reused buffer even
    // for a short last read. A seek leaves the previous block's bytes in the skipped positions.
    private static byte[] Compute(byte[] runtime, byte[] squashFs, ElfSection[] sections)
    {
        using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        var block = new byte[BlockSize];
        long position = 0;
        var pending = 0;
        for (long left = runtime.LongLength + squashFs.LongLength; left > 0; left -= BlockSize)
        {
            var start = position;
            var skip = pending == 0 ? 0 : (pending - 1) % BlockSize + 1;
            position += skip;
            pending -= skip;
            var remaining = BlockSize - skip;

            // Multiple sections can begin in this block. Each prefix read starts at the current
            // file position but overwrites the start of the buffer, as in the reference tool.
            foreach (var section in sections)
            {
                var before = section.Offset - start;
                if (before is <= 0 or >= BlockSize || section.Size == 0)
                {
                    continue;
                }

                Read(block.AsSpan(0, (int)before));
                remaining -= (int)before + section.Size;
                if (remaining < 0)
                {
                    pending = -remaining;
                    remaining = 0;
                }

                position += BlockSize - remaining - before;
            }

            Read(block.AsSpan(BlockSize - remaining));
            md5.AppendData(block);
        }

        return md5.GetHashAndReset();

        // Read across the runtime/SquashFS boundary without allocating a contiguous AppImage.
        void Read(Span<byte> destination)
        {
            if (position < runtime.Length)
            {
                var count = Math.Min(runtime.Length - (int)position, destination.Length);
                runtime.AsSpan((int)position, count).CopyTo(destination);
                position += count;
                destination = destination[count..];
            }

            var offset = position - runtime.Length;
            if (!destination.IsEmpty && offset < squashFs.Length)
            {
                var count = Math.Min(squashFs.Length - (int)offset, destination.Length);
                squashFs.AsSpan((int)offset, count).CopyTo(destination);
                position += count;
            }
        }
    }
}
