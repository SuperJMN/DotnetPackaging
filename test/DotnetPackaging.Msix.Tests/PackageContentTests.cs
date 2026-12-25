using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using CSharpFunctionalExtensions;
using DotnetPackaging;
using DotnetPackaging.Msix;
using DotnetPackaging.Msix.Core.Manifest;
using Xunit;
using Zafiro.DivineBytes;

namespace MsixPackaging.Tests;

public class PackageContentTests
{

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
        using var zip = await Pack(Files(), Ico((16, 32, RasterImage.Solid(16, 16, 255, 0, 0).ToPng()), (0, 32, RasterImage.Solid(256, 256, 0, 0, 255).ToPng())));

        Assert.Equal([0, 0, 255, 255], CenterOf(zip, "Assets/Square150x150Logo.png"));
    }

    [Theory]
    [InlineData(32)]
    [InlineData(24)]
    public async Task Ico_with_a_bitmap_is_an_icon(int bitsPerPixel)
    {
        using var zip = await Pack(Files(), Ico((32, bitsPerPixel, GreenDib(32, bitsPerPixel, mask: 0x00))));

        Assert.Equal([0, 255, 0, 255], CenterOf(zip, "Assets/Square150x150Logo.png"));
    }

    [Fact]
    public async Task Mask_of_an_ico_makes_it_transparent()
    {
        using var zip = await Pack(Files(), Ico((32, 24, GreenDib(32, 24, mask: 0xFF))));

        Assert.Equal(0, CenterOf(zip, "Assets/Square150x150Logo.png")[3]);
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

    // Red, green, blue and alpha
    private static byte[] CenterOf(ZipArchive zip, string name)
    {
        var image = RasterImage.Decode(Read(zip, name)).Value;
        var pixel = image.Height / 2 * image.Width + image.Width / 2;
        return image.Pixels[(pixel * 4)..(pixel * 4 + 4)];
    }

    // A bitmap as icons store it: without file header, with twice the height and followed by the mask
    private static byte[] GreenDib(int size, int bitsPerPixel, byte mask)
    {
        var header = new byte[40];
        BinaryPrimitives.WriteInt32LittleEndian(header, header.Length);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(4), size);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(8), size * 2);
        BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(12), 1);
        BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(14), (short)bitsPerPixel);
        byte[] pixel = bitsPerPixel == 32 ? [0, 255, 0, 255] : [0, 255, 0];
        return [..header, ..Enumerable.Repeat(pixel, size * size).SelectMany(x => x), ..Enumerable.Repeat(mask, size / 8 * size)];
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
