using System.IO.Abstractions;
using CSharpFunctionalExtensions;
using Zafiro.DivineBytes;

namespace DotnetPackaging;

public static class FileByteSource
{
    public static IByteSource OpenRead(IFileInfo file)
    {
        return ByteSource.FromStreamFactory(file.OpenRead, Maybe.From(ContentLength(file)));
    }

    public static IByteSource OpenRead(FileInfo file)
    {
        return OpenRead(new FileInfoWrapper(new FileSystem(), file));
    }

    public static IByteSource OpenRead(string path)
    {
        return OpenRead(new FileInfo(path));
    }

    // The length of a symbolic link is that of the path it stores, but reading it yields the file it points to
    private static long ContentLength(IFileInfo file)
    {
        return file.LinkTarget is not null && file.ResolveLinkTarget(true) is IFileInfo { Exists: true } target
            ? target.Length
            : file.Length;
    }
}
