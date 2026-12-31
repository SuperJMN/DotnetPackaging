namespace DotnetPackaging;

/// <summary>Resizes images with a bicubic filter, first across and then down.</summary>
internal static class ImageResizer
{
    private const int Channels = RasterImage.BytesPerPixel;
    private const int Alpha = 3;
    private const double FilterRadius = 2;

    public static RasterImage Resize(RasterImage image, int width, int height)
    {
        if (image.Width == width && image.Height == height)
        {
            return image;
        }

        var across = ResizeRows(Premultiply(image.Pixels), image.Width, image.Height, width);
        var down = ResizeRows(Transpose(across, width, image.Height), image.Height, width, height);
        return new RasterImage(width, height, ToBytes(Transpose(down, height, width)));
    }

    private static float[] ResizeRows(float[] pixels, int width, int rows, int targetWidth)
    {
        var contributions = Enumerable.Range(0, targetWidth).Select(x => ContributionsTo(x, width, targetWidth)).ToArray();
        var result = new float[targetWidth * rows * Channels];
        for (var row = 0; row < rows; row++)
        {
            for (var x = 0; x < targetWidth; x++)
            {
                var (first, weights) = contributions[x];
                var target = (row * targetWidth + x) * Channels;
                for (var i = 0; i < weights.Length; i++)
                {
                    var source = (row * width + Math.Clamp(first + i, 0, width - 1)) * Channels;
                    for (var channel = 0; channel < Channels; channel++)
                    {
                        result[target + channel] += pixels[source + channel] * weights[i];
                    }
                }
            }
        }

        return result;
    }

    // When shrinking, the filter widens so that every source pixel counts
    private static (int First, float[] Weights) ContributionsTo(int position, int width, int targetWidth)
    {
        var scale = (double)width / targetWidth;
        var filterScale = Math.Max(1, scale);
        var center = (position + 0.5) * scale - 0.5;
        var first = (int)Math.Ceiling(center - FilterRadius * filterScale);
        var last = (int)Math.Floor(center + FilterRadius * filterScale);
        var weights = Enumerable.Range(first, last - first + 1).Select(pixel => Bicubic((pixel - center) / filterScale)).ToArray();
        var total = weights.Sum();
        return (first, weights.Select(weight => (float)(weight / total)).ToArray());
    }

    private static double Bicubic(double distance)
    {
        var x = Math.Abs(distance);
        return x switch
        {
            <= 1 => (1.5 * x - 2.5) * x * x + 1,
            < FilterRadius => ((-0.5 * x + 2.5) * x - 4) * x + 2,
            _ => 0,
        };
    }

    // Without this, the colour of transparent pixels would bleed into the visible ones
    private static float[] Premultiply(byte[] pixels)
    {
        var result = new float[pixels.Length];
        for (var offset = 0; offset < pixels.Length; offset += Channels)
        {
            var alpha = pixels[offset + Alpha];
            result[offset + Alpha] = alpha;
            for (var channel = 0; channel < Alpha; channel++)
            {
                result[offset + channel] = pixels[offset + channel] * alpha / 255f;
            }
        }

        return result;
    }

    private static byte[] ToBytes(float[] premultiplied)
    {
        var result = new byte[premultiplied.Length];
        for (var offset = 0; offset < premultiplied.Length; offset += Channels)
        {
            var alpha = ToByte(premultiplied[offset + Alpha]);
            if (alpha == 0)
            {
                continue;
            }

            result[offset + Alpha] = alpha;
            for (var channel = 0; channel < Alpha; channel++)
            {
                result[offset + channel] = ToByte(premultiplied[offset + channel] * 255 / premultiplied[offset + Alpha]);
            }
        }

        return result;
    }

    private static byte ToByte(float value) => (byte)Math.Clamp(MathF.Round(value), 0, 255);

    private static float[] Transpose(float[] pixels, int width, int height)
    {
        var result = new float[pixels.Length];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                Array.Copy(pixels, (y * width + x) * Channels, result, (x * height + y) * Channels, Channels);
            }
        }

        return result;
    }
}
