using System.Buffers.Binary;
using System.IO.Compression;

namespace DotnetPackaging;

/// <summary>Writes 8 bit RGBA PNG images.</summary>
internal static class PngEncoder
{
    private const byte RgbaColorType = 6;
    private const byte UpFilter = 2;
    private static readonly byte[] Signature = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];

    public static byte[] Encode(RasterImage image)
    {
        using var png = new MemoryStream();
        png.Write(Signature);
        WriteChunk(png, "IHDR"u8, Header(image));
        WriteChunk(png, "IDAT"u8, CompressedRows(image));
        WriteChunk(png, "IEND"u8, []);
        return png.ToArray();
    }

    private static byte[] Header(RasterImage image)
    {
        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, image.Width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), image.Height);
        header[8] = 8;
        header[9] = RgbaColorType;
        return header;
    }

    // Each row is stored as its difference with the one above, which compresses better
    private static byte[] CompressedRows(RasterImage image)
    {
        var rowLength = image.Width * RasterImage.BytesPerPixel;
        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
        {
            var row = new byte[rowLength + 1];
            row[0] = UpFilter;
            for (var offset = 0; offset < image.Pixels.Length; offset += rowLength)
            {
                for (var i = 0; i < rowLength; i++)
                {
                    var above = offset == 0 ? 0 : image.Pixels[offset - rowLength + i];
                    row[i + 1] = (byte)(image.Pixels[offset + i] - above);
                }

                zlib.Write(row);
            }
        }

        return compressed.ToArray();
    }

    private static void WriteChunk(Stream png, ReadOnlySpan<byte> type, byte[] data)
    {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
        png.Write(number);
        png.Write(type);
        png.Write(data);
        BinaryPrimitives.WriteUInt32BigEndian(number, ~Crc(Crc(uint.MaxValue, type), data));
        png.Write(number);
    }

    private static uint Crc(uint crc, ReadOnlySpan<byte> data)
    {
        foreach (var value in data)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) == 0 ? crc >> 1 : crc >> 1 ^ 0xEDB88320;
            }
        }

        return crc;
    }
}
