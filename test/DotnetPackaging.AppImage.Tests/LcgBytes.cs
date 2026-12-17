using CSharpFunctionalExtensions;
using Zafiro.DivineBytes;

namespace DotnetPackaging.AppImage.Tests;

/// <summary>
/// Deterministic pseudo-random bytes: s = s * 1103515245 + 12345 (mod 2^32) from s = 1, and each byte is
/// (s >> 16) &amp; 0xFF. TestFiles/Zsync/README.md generates the same bytes to feed zsyncmake.
/// </summary>
internal static class LcgBytes
{
    public static IByteSource Source(long length)
    {
        return ByteSource.FromStreamFactory(() => new LcgStream(length), Maybe.From(length));
    }

    public static IByteSource SourceOfUnknownLength(long length)
    {
        return ByteSource.FromStreamFactory(() => new LcgStream(length), Maybe<long>.None);
    }

    private sealed class LcgStream(long length) : Stream
    {
        private uint state = 1;
        private long position;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => length;

        public override long Position
        {
            get => position;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var toRead = (int)Math.Min(count, length - position);
            for (var i = 0; i < toRead; i++)
            {
                state = unchecked(state * 1103515245 + 12345);
                buffer[offset + i] = (byte)(state >> 16);
            }

            position += toRead;
            return toRead;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
