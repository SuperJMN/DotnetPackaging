using System.Reflection.PortableExecutable;
using CSharpFunctionalExtensions;

namespace DotnetPackaging.Msix.Core.Manifest;

/// <summary>
/// The program that the manifest starts, and what the manifest declares about it.
/// </summary>
internal static class MainExecutable
{
    // The .NET runtime publishes it next to self-contained applications
    private const string CrashDumpTool = "createdump.exe";

    /// <summary>
    /// Path, inside the package, of the given executable or, when there is none, of the only one in the root.
    /// </summary>
    public static Result<INamedByteSourceWithPath> Find(IContainer container, Maybe<string> name)
    {
        var executables = container.ResourcesWithPathsRecursive()
            .Where(file => file.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            .Where(file => !file.Name.Equals(CrashDumpTool, StringComparison.OrdinalIgnoreCase))
            .ToList();

        return name.Match(
            wanted => executables.TryFirst(file => PathOf(file).Equals(Normalize(wanted), StringComparison.OrdinalIgnoreCase))
                .ToResult($"The executable '{wanted}' is not among the files to package. {Describe(executables)}"),
            () => OnlyOne(executables.Where(file => !PathOf(file).Contains('\\')).ToList()));
    }

    public static string PathOf(INamedByteSourceWithPath file) => Normalize(file.FullPath().ToString());

    /// <summary>
    /// The architecture that the executable was built for, as the manifest names it.
    /// </summary>
    public static Task<Result<string>> ArchitectureOf(INamedByteSourceWithPath executable)
    {
        return executable.ReadAll()
            .Bind(content => Result.Try(
                () => new PEHeaders(new MemoryStream(content)),
                exception => $"'{executable.Name}' is not a Windows executable: {exception.Message}"))
            .Bind(headers => ArchitectureOf(headers)
                .ToResult($"'{executable.Name}' is built for {headers.CoffHeader.Machine}, which MSIX packages do not support here."));
    }

    private static Maybe<string> ArchitectureOf(PEHeaders headers)
    {
        return headers.CoffHeader.Machine switch
        {
            Machine.Amd64 => "x64",
            Machine.Arm64 => "arm64",
            Machine.I386 when IsAnyCpu(headers) => "neutral",
            Machine.I386 => "x86",
            _ => Maybe<string>.None
        };
    }

    private static bool IsAnyCpu(PEHeaders headers)
    {
        return headers.CorHeader is { } managed
               && managed.Flags.HasFlag(CorFlags.ILOnly)
               && !managed.Flags.HasFlag(CorFlags.Requires32Bit);
    }

    private static Result<INamedByteSourceWithPath> OnlyOne(IReadOnlyList<INamedByteSourceWithPath> candidates)
    {
        return candidates.Count == 1
            ? Result.Success(candidates[0])
            : Result.Failure<INamedByteSourceWithPath>($"Cannot tell which executable the package starts, so its name has to be given. {Describe(candidates)}");
    }

    private static string Describe(IReadOnlyCollection<INamedByteSourceWithPath> executables)
    {
        return executables.Count == 0
            ? "There are no executables (.exe)."
            : $"Executables found: {string.Join(", ", executables.Select(PathOf))}.";
    }

    private static string Normalize(string path) => path.Replace('/', '\\');
}
