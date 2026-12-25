using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using CSharpFunctionalExtensions;
using DotnetPackaging.Msix;
using DotnetPackaging.Msix.Core.Manifest;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Bmp;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;
using Zafiro.DivineBytes;

namespace MsixPackaging.Tests;

public class PackageContentTests
{
    private const int BitmapFileHeaderSize = 14;

    [Fact]
    public async Task Directory_without_manifest_cannot_be_packed_without_metadata()
    {
        var result = await new MsixPackager().Pack(Files(), Maybe<AppManifestMetadata>.None);

        Assert.True(result.IsFailure);
        Assert.Contains("AppxManifest.xml", result.Error);
    }

    [Fact]
    public async Task Every_image_of_the_manifest_is_in_the_package_when_there_is_no_icon()
    {
        using var zip = await Pack(Files());

        var manifest = XDocument.Load(zip.GetEntry("AppxManifest.xml")!.Open());
        var images = manifest.Descendants().Attributes().Select(attribute => attribute.Value)
            .Concat(manifest.Descendants().Where(element => !element.HasElements).Select(element => element.Value))
            .Where(value => value.EndsWith(".png"))
            .Select(value => value.Replace('\\', '/'))
            .ToList();
        Assert.Equal(6, images.Count);
        Assert.All(images, image => Assert.NotNull(zip.GetEntry(image)));
    }

    [Fact]
    public async Task Images_of_the_application_are_kept_when_there_is_no_icon()
    {
        var logo = new byte[] { 1, 2, 3 };
        var assets = new Container("Assets", [new Resource("StoreLogo.png", ByteSource.FromBytes(logo))], []);

        using var zip = await Pack(new RootContainer(Files().Resources, [assets]));

        Assert.Equal(logo, Read(zip, "Assets/StoreLogo.png"));
        Assert.NotNull(zip.GetEntry("Assets/Square44x44Logo.png"));
    }

    [Fact]
    public async Task Manifest_declares_a_real_language()
    {
        using var zip = await Pack(Files());

        var manifest = Encoding.UTF8.GetString(Read(zip, "AppxManifest.xml"));

        Assert.Contains("Language=\"en-US\"", manifest);
    }

    [Fact]
    public async Task Part_names_are_escaped_and_the_block_map_keeps_the_file_names()
    {
        var folder = new Container("My docs", [new Resource("LICENSE", ByteSource.FromString("text"))], []);

        using var zip = await Pack(new RootContainer([new Resource("My App.exe", ByteSource.FromString("exe"))], [folder]));

        Assert.NotNull(zip.GetEntry("My%20App.exe"));
        Assert.NotNull(zip.GetEntry("My%20docs/LICENSE"));
        var blockMap = Encoding.UTF8.GetString(Read(zip, "AppxBlockMap.xml"));
        Assert.Contains("<File Name=\"My App.exe\" Size=\"3\" LfhSize=\"42\">", blockMap);
        Assert.Contains("<File Name=\"My docs\\LICENSE\"", blockMap);
        Assert.Contains("PartName=\"/My%20docs/LICENSE\"", Encoding.UTF8.GetString(Read(zip, "[Content_Types].xml")));
    }

    [Fact]
    public async Task Ico_with_a_png_image_is_an_icon()
    {
        using var zip = await Pack(Files(), Ico((16, 32, Png(16, Color.Red)), (0, 32, Png(256, Color.Blue))));

        Assert.Equal(Color.Blue.ToPixel<Rgba32>(), CenterOf(zip, "Assets/Square150x150Logo.png"));
    }

    [Theory]
    [InlineData(BmpBitsPerPixel.Pixel32)]
    [InlineData(BmpBitsPerPixel.Pixel24)]
    public async Task Ico_with_a_bitmap_is_an_icon(BmpBitsPerPixel depth)
    {
        using var zip = await Pack(Files(), Ico((32, (int)depth, Dib(32, Color.Lime, depth, mask: 0x00))));

        Assert.Equal(Color.Lime.ToPixel<Rgba32>(), CenterOf(zip, "Assets/Square150x150Logo.png"));
    }

    [Fact]
    public async Task Mask_of_an_ico_makes_it_transparent()
    {
        using var zip = await Pack(Files(), Ico((32, 24, Dib(32, Color.Lime, BmpBitsPerPixel.Pixel24, mask: 0xFF))));

        Assert.Equal(0, CenterOf(zip, "Assets/Square150x150Logo.png").A);
    }

    private static RootContainer Files() => new([new Resource("App.exe", ByteSource.FromString("exe"))], []);

    private static async Task<ZipArchive> Pack(IContainer files, Maybe<byte[]> icon = default)
    {
        var result = await new MsixPackager()
            .Pack(files, new AppManifestMetadata { ProcessorArchitecture = "x64" }, sourceIcon: icon)
            .Bind(package => package.ReadAll());
        Assert.True(result.IsSuccess, result.IsFailure ? result.Error : "");
        return new ZipArchive(new MemoryStream(result.Value));
    }

    private static byte[] Read(ZipArchive zip, string name)
    {
        using var stream = zip.GetEntry(name)!.Open();
        using var content = new MemoryStream();
        stream.CopyTo(content);
        return content.ToArray();
    }

    private static Rgba32 CenterOf(ZipArchive zip, string name)
    {
        using var image = Image.Load<Rgba32>(Read(zip, name));
        return image[image.Width / 2, image.Height / 2];
    }

    private static byte[] Png(int size, Color color)
    {
        using var image = new Image<Rgba32>(size, size, color.ToPixel<Rgba32>());
        using var stream = new MemoryStream();
        image.SaveAsPng(stream);
        return stream.ToArray();
    }

    // A bitmap as icons store it: without file header, with twice the height and followed by the mask
    private static byte[] Dib(int size, Color color, BmpBitsPerPixel depth, byte mask)
    {
        using var image = new Image<Rgba32>(size, size, color.ToPixel<Rgba32>());
        using var stream = new MemoryStream();
        image.SaveAsBmp(stream, new BmpEncoder { BitsPerPixel = depth });
        var bitmap = stream.ToArray()[BitmapFileHeaderSize..];
        BinaryPrimitives.WriteInt32LittleEndian(bitmap.AsSpan(8), size * 2);
        return [..bitmap, ..Enumerable.Repeat(mask, size / 8 * size)];
    }

    private static byte[] Ico(params (int Width, int Bits, byte[] Content)[] images)
    {
        var offset = 6 + 16 * images.Length;
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write((short)0);
        writer.Write((short)1);
        writer.Write((short)images.Length);
        foreach (var image in images)
        {
            writer.Write((byte)image.Width);
            writer.Write((byte)image.Width);
            writer.Write((short)0);
            writer.Write((short)1);
            writer.Write((short)image.Bits);
            writer.Write(image.Content.Length);
            writer.Write(offset);
            offset += image.Content.Length;
        }

        foreach (var image in images)
        {
            writer.Write(image.Content);
        }

        return stream.ToArray();
    }
}
