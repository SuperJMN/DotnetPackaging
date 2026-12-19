using Zafiro.DivineBytes;

namespace DotnetPackaging.AppImage.Core;

internal static class AppImageExtensions
{
    public static Task<Result<IByteSource>> ToByteSource(this AppImageContainer appImageContainer)
    {
        return SquashFS.Create(appImageContainer.Container)
            .Bind(squashFs => appImageContainer.Runtime.ReadAll()
                .Bind(runtime => AppImageDigest.Embed(runtime, squashFs)
                    .Map(() => ByteSource.FromBytes(runtime).Append(ByteSource.FromBytes(squashFs)))));
    }
}
