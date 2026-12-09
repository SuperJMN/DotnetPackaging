using System.Reactive.Linq;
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

    public IObservable<byte[]> Bytes => source.Bytes;
    public Maybe<long> Length => source.Length;

    public IDisposable Subscribe(IObserver<byte[]> observer)
    {
        return source.Subscribe(observer);
    }
    
    public int Size { get; }

    public static Task<Result<IIcon>> FromByteSource(IByteSource data)
    {
        return Result.Try(async () =>
            {
                var chunks = await data.Bytes.ToList();
                return Image.Load(chunks.SelectMany(x => x).ToArray());
            }, ex => ex is UnknownImageFormatException ? "Unsupported or invalid image format" : ex.Message)
            .Bind(async image =>
            {
                using (image)
                {
                    return await FromImage(image);
                }
            });
    }
}
