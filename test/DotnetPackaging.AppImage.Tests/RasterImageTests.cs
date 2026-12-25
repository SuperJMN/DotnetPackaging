using FluentAssertions;
using Zafiro.DivineBytes;

namespace DotnetPackaging.AppImage.Tests;

public class RasterImageTests
{
    [Fact]
    public void Png_keeps_every_pixel()
    {
        var pixels = new byte[5 * 3 * 4];
        new Random(1).NextBytes(pixels);

        var decoded = RasterImage.Decode(new RasterImage(5, 3, pixels).ToPng()).Value;

        decoded.Width.Should().Be(5);
        decoded.Height.Should().Be(3);
        decoded.Pixels.Should().Equal(pixels);
    }

    [Theory]
    [InlineData(16)]
    [InlineData(100)]
    [InlineData(333)]
    public void Resizing_a_solid_image_keeps_its_color(int size)
    {
        var resized = RasterImage.Solid(100, 100, 200, 100, 50, 128).FitTo(size, size);

        // The color of a translucent pixel loses precision when multiplied by its alpha
        resized.Pixels.Chunk(4).Should().OnlyContain(pixel =>
            Math.Abs(pixel[0] - 200) <= 1 && Math.Abs(pixel[1] - 100) <= 1 && Math.Abs(pixel[2] - 50) <= 1 && pixel[3] == 128);
    }

    [Fact]
    public void Fitting_keeps_the_proportions_and_centers_the_image()
    {
        var fitted = RasterImage.Solid(20, 10, 255, 0, 0).FitTo(40, 40);

        AlphaAt(20, 9).Should().Be(0);
        AlphaAt(20, 10).Should().Be(255);
        AlphaAt(0, 20).Should().Be(255);
        AlphaAt(39, 29).Should().Be(255);
        AlphaAt(20, 30).Should().Be(0);

        byte AlphaAt(int x, int y) => fitted.Pixels[(y * 40 + x) * 4 + 3];
    }

    [Fact]
    public void Color_of_transparent_pixels_does_not_bleed_when_shrinking()
    {
        // Left half opaque red, right half transparent green
        var pixels = Enumerable.Range(0, 64 * 64).SelectMany(i => i % 64 < 32 ? new byte[] { 255, 0, 0, 255 } : [0, 255, 0, 0]).ToArray();

        var shrunk = new RasterImage(64, 64, pixels).FitTo(10, 10);

        shrunk.Pixels.Chunk(4).Should().OnlyContain(pixel => pixel[1] == 0);
    }

    [Fact]
    public async Task Icons_are_square_and_their_size_is_a_power_of_two()
    {
        var icon = await Icon.FromByteSource(ByteSource.FromBytes(RasterImage.Solid(100, 60, 1, 2, 3).ToPng()));

        icon.Value.Size.Should().Be(128);
        var image = RasterImage.Decode((await icon.Value.ReadAll()).Value).Value;
        image.Width.Should().Be(128);
        image.Height.Should().Be(128);
    }
}
