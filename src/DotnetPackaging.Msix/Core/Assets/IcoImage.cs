using System.Buffers.Binary;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace DotnetPackaging.Msix.Core.Assets;

/// <summary>
/// Reads the largest image of a Windows icon (.ico), which ImageSharp cannot decode by itself.
/// </summary>
internal static class IcoImage
{
    private const int DirectorySize = 6;
    private const int DirectoryEntrySize = 16;
    private const int BitmapFileHeaderSize = 14;
    private static readonly byte[] IcoMagic = [0, 0, 1, 0];
    private static readonly byte[] PngMagic = [0x89, 0x50, 0x4E, 0x47];

    public static bool IsIco(ReadOnlySpan<byte> data) => data.Length > DirectorySize && data.StartsWith(IcoMagic);

    public static Image<Rgba32> Load(byte[] ico)
    {
        var count = BinaryPrimitives.ReadUInt16LittleEndian(ico.AsSpan(4));
        var largest = Enumerable.Range(0, count)
            .Select(index => ico.AsSpan(DirectorySize + index * DirectoryEntrySize, DirectoryEntrySize).ToArray())
            .Select(entry => new
            {
                Width = entry[0] == 0 ? 256 : entry[0],
                BitsPerPixel = BinaryPrimitives.ReadUInt16LittleEndian(entry.AsSpan(6)),
                Size = BinaryPrimitives.ReadInt32LittleEndian(entry.AsSpan(8)),
                Offset = BinaryPrimitives.ReadInt32LittleEndian(entry.AsSpan(12))
            })
            .OrderByDescending(entry => entry.Width)
            .ThenByDescending(entry => entry.BitsPerPixel)
            .First();

        var content = ico.AsSpan(largest.Offset, largest.Size);
        return content.StartsWith(PngMagic) ? Image.Load<Rgba32>(content) : LoadBitmap(content);
    }

    // The image is a BMP without file header, whose height counts the pixels and then a 1 bit transparency mask
    private static Image<Rgba32> LoadBitmap(ReadOnlySpan<byte> dib)
    {
        var headerSize = BinaryPrimitives.ReadInt32LittleEndian(dib);
        var width = BinaryPrimitives.ReadInt32LittleEndian(dib[4..]);
        var height = BinaryPrimitives.ReadInt32LittleEndian(dib[8..]) / 2;
        var bitsPerPixel = BinaryPrimitives.ReadUInt16LittleEndian(dib[14..]);
        var declaredColors = BinaryPrimitives.ReadInt32LittleEndian(dib[32..]);
        var colors = bitsPerPixel > 8 ? 0 : declaredColors == 0 ? 1 << bitsPerPixel : declaredColors;
        var pixelsOffset = headerSize + colors * 4;
        var maskOffset = pixelsOffset + Stride(width, bitsPerPixel) * height;

        var bmp = new byte[BitmapFileHeaderSize + maskOffset];
        bmp[0] = (byte)'B';
        bmp[1] = (byte)'M';
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(2), bmp.Length);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(10), BitmapFileHeaderSize + pixelsOffset);
        dib[..maskOffset].CopyTo(bmp.AsSpan(BitmapFileHeaderSize));
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(BitmapFileHeaderSize + 8), height);

        var image = Image.Load<Rgba32>(bmp);
        if (bitsPerPixel < 32)
        {
            ApplyMask(image, dib[maskOffset..].ToArray());
        }

        return image;
    }

    private static void ApplyMask(Image<Rgba32> image, byte[] mask)
    {
        var stride = Stride(image.Width, 1);
        for (var y = 0; y < image.Height; y++)
        {
            var row = (image.Height - 1 - y) * stride;
            for (var x = 0; x < image.Width; x++)
            {
                if ((mask[row + x / 8] & (0x80 >> (x % 8))) != 0)
                {
                    image[x, y] = new Rgba32(0, 0, 0, 0);
                }
            }
        }
    }

    // Rows are padded to 4 bytes
    private static int Stride(int width, int bitsPerPixel) => (width * bitsPerPixel + 31) / 32 * 4;
}
