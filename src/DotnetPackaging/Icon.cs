using CSharpFunctionalExtensions;
using Zafiro.DivineBytes;

namespace DotnetPackaging;

public class Icon : IIcon
{
    private readonly IByteSource source;

    private Icon(IByteSource source, int size)
    {
        this.source = source;
        Size = size;
    }

    public IAsyncEnumerable<ReadOnlyMemory<byte>> Chunks => source.Chunks;
    public Maybe<long> Length => source.Length;

    public int Size { get; }

    /// <summary>
    /// Creates a square PNG icon, whose size is a power of two, from a PNG, JPEG, BMP, GIF, TGA or PSD image.
    /// </summary>
    public static Task<Result<IIcon>> FromByteSource(IByteSource data)
    {
        return data.ReadAll()
            .Bind(RasterImage.Decode)
            .Map(FromImage);
    }

    private static IIcon FromImage(RasterImage image)
    {
        var size = MathMixin.NextPowerOfTwo(Math.Max(image.Width, image.Height));
        return new Icon(ByteSource.FromBytes(image.FitTo(size, size).ToPng()), size);
    }
}
