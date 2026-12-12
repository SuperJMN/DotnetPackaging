using CSharpFunctionalExtensions;
using Zafiro.DivineBytes;

namespace DotnetPackaging.Dmg;

internal static class TemporaryFileByteSource
{
    public static IByteSource OpenReadAndDelete(string path)
    {
        var length = new FileInfo(path).Length;
        return ByteSource
            .FromStreamFactory(() => File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read), Maybe.From(length))
            .Finally(() => TryDelete(path));
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
        }
    }
}
