using CSharpFunctionalExtensions;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Png;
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

    public static Task<Result<IIcon>> FromImage(Image image)
    {
        return Result.Try(async () =>
        {
            await using var memoryStream = new MemoryStream();
            var icon = image.Iconize();
            await icon.SaveAsync(memoryStream, PngFormat.Instance);
            var bytes = memoryStream.ToArray();
            return (IIcon)new Icon(ByteSource.FromBytes(bytes), icon.Width);
        });
    }

    public IAsyncEnumerable<ReadOnlyMemory<byte>> Chunks => source.Chunks;
    public Maybe<long> Length => source.Length;

    public int Size { get; }

    public static Task<Result<IIcon>> FromByteSource(IByteSource data)
    {
        return data.ReadAll()
            .Bind(bytes => Result.Try(() => Image.Load(bytes), ex => ex is UnknownImageFormatException ? "Unsupported or invalid image format" : ex.Message))
            .Bind(async image =>
            {
                using (image)
                {
                    return await FromImage(image);
                }
            });
    }
}
