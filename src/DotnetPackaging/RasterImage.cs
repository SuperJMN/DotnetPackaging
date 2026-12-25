using StbImageSharp;

namespace DotnetPackaging;

/// <summary>
/// An image in memory, with 4 bytes per pixel: red, green, blue and alpha (not premultiplied), from top to bottom.
/// </summary>
internal sealed record RasterImage(int Width, int Height, byte[] Pixels)
{
    public const int BytesPerPixel = 4;

    public static RasterImage Solid(int width, int height, byte red, byte green, byte blue, byte alpha = 255)
    {
        var pixels = new byte[width * height * BytesPerPixel];
        for (var offset = 0; offset < pixels.Length; offset += BytesPerPixel)
        {
            pixels[offset] = red;
            pixels[offset + 1] = green;
            pixels[offset + 2] = blue;
            pixels[offset + 3] = alpha;
        }

        return new RasterImage(width, height, pixels);
    }

    /// <summary>Reads a PNG, JPEG, BMP, GIF, TGA or PSD image.</summary>
    public static Result<RasterImage> Decode(byte[] encoded)
    {
        return Result.Try(
                () => ImageResult.FromMemory(encoded, ColorComponents.RedGreenBlueAlpha),
                _ => "Unsupported or invalid image format")
            .Map(image => new RasterImage(image.Width, image.Height, image.Data));
    }

    public byte[] ToPng() => PngEncoder.Encode(this);

    /// <summary>Scales the image to fit the given size, keeping its proportions and centring it over a transparent background.</summary>
    public RasterImage FitTo(int width, int height)
    {
        var scale = Math.Min((double)width / Width, (double)height / Height);
        var scaled = ImageResizer.Resize(
            this,
            Math.Clamp((int)Math.Round(Width * scale), 1, width),
            Math.Clamp((int)Math.Round(Height * scale), 1, height));

        return scaled.Width == width && scaled.Height == height ? scaled : scaled.CentredIn(width, height);
    }

    private RasterImage CentredIn(int width, int height)
    {
        var canvas = new byte[width * height * BytesPerPixel];
        var left = (width - Width) / 2;
        var top = (height - Height) / 2;
        for (var row = 0; row < Height; row++)
        {
            Pixels.AsSpan(row * Width * BytesPerPixel, Width * BytesPerPixel)
                .CopyTo(canvas.AsSpan(((top + row) * width + left) * BytesPerPixel));
        }

        return new RasterImage(width, height, canvas);
    }
}
