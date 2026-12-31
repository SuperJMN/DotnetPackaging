using CSharpFunctionalExtensions;

namespace DotnetPackaging.Msix.Core.Assets;

/// <summary>
/// Generates MSIX visual assets required by the Store from a single source icon.
/// All assets are placed under Assets\ with standard names.
/// </summary>
internal static class MsixAssetGenerator
{
    public record AssetSpec(string RelativePath, int Width, int Height);

    public static readonly IReadOnlyList<AssetSpec> RequiredAssets = new[]
    {
        new AssetSpec(@"Assets\StoreLogo.png", 50, 50),
        new AssetSpec(@"Assets\Square44x44Logo.png", 44, 44),
        new AssetSpec(@"Assets\Square150x150Logo.png", 150, 150),
        new AssetSpec(@"Assets\Wide310x150Logo.png", 310, 150),
        new AssetSpec(@"Assets\Square310x310Logo.png", 310, 310),
        new AssetSpec(@"Assets\SplashScreen.png", 620, 300),
    };

    public static Result<IReadOnlyDictionary<string, byte[]>> Generate(byte[] sourceIcon)
    {
        return Result.Try(() => IcoImage.IsIco(sourceIcon) ? IcoImage.Load(sourceIcon) : RasterImage.Decode(sourceIcon))
            .Bind(source => source)
            .Map(Render);
    }

    public static Result<IReadOnlyDictionary<string, byte[]>> GeneratePlaceholders()
    {
        return Result.Success(Render(RasterImage.Solid(1, 1, 0x60, 0x7D, 0x8B)));
    }

    private static IReadOnlyDictionary<string, byte[]> Render(RasterImage source)
    {
        return RequiredAssets.ToDictionary(
            spec => spec.RelativePath,
            spec => source.FitTo(spec.Width, spec.Height).ToPng(),
            StringComparer.OrdinalIgnoreCase);
    }
}
