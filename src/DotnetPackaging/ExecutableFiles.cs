using Zafiro.DivineBytes;

namespace DotnetPackaging;

/// <summary>
/// Finds the files that need execution permission once installed: ELF programs and scripts with a "#!" line.
/// The content decides, because Windows has no such permission and NuGet sets it on files that are not programs.
/// </summary>
public static class ExecutableFiles
{
    private const int HeaderLength = 18;
    private const int ElfTypeOffset = 16;
    private const int ElfExecutable = 2;
    private const int ElfSharedObject = 3;

    /// <returns>The paths of those files, relative to the container, plus that of the main executable.</returns>
    public static Task<Result<IReadOnlySet<string>>> Find(IContainer container, string mainExecutable)
    {
        return container.ResourcesWithPathsRecursive()
            .Where(file => !IsSharedLibrary(file.Name))
            .Select(file => IsProgram(file).Map(isProgram => (Path: file.FullPath().ToString(), IsProgram: isProgram)))
            .CombineInOrder()
            .Map(files => (IReadOnlySet<string>)files
                .Where(file => file.IsProgram)
                .Select(file => file.Path)
                .Append(mainExecutable)
                .ToHashSet(StringComparer.Ordinal));
    }

    private static bool IsSharedLibrary(string name)
    {
        return name.EndsWith(".so", StringComparison.OrdinalIgnoreCase)
               || name.Contains(".so.", StringComparison.OrdinalIgnoreCase);
    }

    private static Task<Result<bool>> IsProgram(INamedByteSourceWithPath file)
    {
        return file.Take(HeaderLength).ReadAll()
            .Map(header => IsScript(header) || IsElfProgram(header))
            .MapError(error => $"Could not read '{file.FullPath()}': {error}");
    }

    private static bool IsScript(byte[] header) => header.AsSpan().StartsWith("#!"u8);

    private static bool IsElfProgram(byte[] header)
    {
        return header.Length == HeaderLength
               && header.AsSpan().StartsWith("\u007fELF"u8)
               && BitConverter.ToInt16(header, ElfTypeOffset) is ElfExecutable or ElfSharedObject;
    }
}
