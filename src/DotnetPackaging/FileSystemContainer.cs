using System.IO.Abstractions;
using Zafiro.DivineBytes;

namespace DotnetPackaging;

/// <summary>
/// The contents of a directory on disk. A symbolic link to a file is packaged as a copy of the file it points to.
/// </summary>
public sealed class FileSystemContainer(IDirectoryInfo directory) : INamedContainer
{
    public FileSystemContainer(DirectoryInfo directory)
        : this(new DirectoryInfoWrapper(new FileSystem(), directory))
    {
    }

    public string Name => directory.Name;

    public IEnumerable<INamedContainer> Subcontainers =>
        directory.GetDirectories().Select(subdirectory => new FileSystemContainer(subdirectory));

    public IEnumerable<INamedByteSource> Resources =>
        directory.GetFiles().Select(file => new Resource(file.Name, FileByteSource.OpenRead(file)));
}
