using System.Buffers.Binary;
using System.Numerics;

namespace DotnetPackaging.AppImage.Core;

/// <summary>
/// MD4 (RFC 1320), the block checksum of the zsync format. .NET has no MD4, and it is used here only to match zsync,
/// never for security.
/// </summary>
internal static class Md4
{
    public const int HashSize = 16;

    public static void Hash(ReadOnlySpan<byte> data, Span<byte> destination)
    {
        uint a = 0x67452301, b = 0xefcdab89, c = 0x98badcfe, d = 0x10325476;

        var fullBlocks = data.Length / 64;
        for (var block = 0; block < fullBlocks; block++)
        {
            Compress(data.Slice(block * 64, 64), ref a, ref b, ref c, ref d);
        }

        // Padding: 0x80, zeros up to 56 bytes modulo 64, then the length in bits as a little-endian 64-bit number
        var rest = data[(fullBlocks * 64)..];
        Span<byte> tail = stackalloc byte[128];
        tail.Clear();
        rest.CopyTo(tail);
        tail[rest.Length] = 0x80;
        var tailLength = rest.Length < 56 ? 64 : 128;
        BinaryPrimitives.WriteUInt64LittleEndian(tail[(tailLength - 8)..], (ulong)data.Length * 8);
        for (var offset = 0; offset < tailLength; offset += 64)
        {
            Compress(tail.Slice(offset, 64), ref a, ref b, ref c, ref d);
        }

        BinaryPrimitives.WriteUInt32LittleEndian(destination, a);
        BinaryPrimitives.WriteUInt32LittleEndian(destination[4..], b);
        BinaryPrimitives.WriteUInt32LittleEndian(destination[8..], c);
        BinaryPrimitives.WriteUInt32LittleEndian(destination[12..], d);
    }

    private static void Compress(ReadOnlySpan<byte> block, ref uint a, ref uint b, ref uint c, ref uint d)
    {
        Span<uint> x = stackalloc uint[16];
        for (var i = 0; i < 16; i++)
        {
            x[i] = BinaryPrimitives.ReadUInt32LittleEndian(block[(i * 4)..]);
        }

        uint aa = a, bb = b, cc = c, dd = d;

        for (var i = 0; i < 16; i += 4)
        {
            a = BitOperations.RotateLeft(a + F(b, c, d) + x[i], 3);
            d = BitOperations.RotateLeft(d + F(a, b, c) + x[i + 1], 7);
            c = BitOperations.RotateLeft(c + F(d, a, b) + x[i + 2], 11);
            b = BitOperations.RotateLeft(b + F(c, d, a) + x[i + 3], 19);
        }

        for (var i = 0; i < 4; i++)
        {
            a = BitOperations.RotateLeft(a + G(b, c, d) + x[i] + 0x5A827999, 3);
            d = BitOperations.RotateLeft(d + G(a, b, c) + x[i + 4] + 0x5A827999, 5);
            c = BitOperations.RotateLeft(c + G(d, a, b) + x[i + 8] + 0x5A827999, 9);
            b = BitOperations.RotateLeft(b + G(c, d, a) + x[i + 12] + 0x5A827999, 13);
        }

        ReadOnlySpan<int> order = [0, 2, 1, 3];
        foreach (var i in order)
        {
            a = BitOperations.RotateLeft(a + H(b, c, d) + x[i] + 0x6ED9EBA1, 3);
            d = BitOperations.RotateLeft(d + H(a, b, c) + x[i + 8] + 0x6ED9EBA1, 9);
            c = BitOperations.RotateLeft(c + H(d, a, b) + x[i + 4] + 0x6ED9EBA1, 11);
            b = BitOperations.RotateLeft(b + H(c, d, a) + x[i + 12] + 0x6ED9EBA1, 15);
        }

        a += aa;
        b += bb;
        c += cc;
        d += dd;
    }

    private static uint F(uint x, uint y, uint z) => (x & y) | (~x & z);
    private static uint G(uint x, uint y, uint z) => (x & y) | (x & z) | (y & z);
    private static uint H(uint x, uint y, uint z) => x ^ y ^ z;
}
