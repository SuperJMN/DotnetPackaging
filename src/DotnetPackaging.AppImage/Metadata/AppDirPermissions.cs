using CSharpFunctionalExtensions;
using Zafiro.DivineBytes;
using Zafiro.DivineBytes.Unix;

namespace DotnetPackaging.AppImage.Metadata;

/// <summary>Gives execution permission to the directories and programs of an AppDir, and only to them.</summary>
internal static class AppDirPermissions
{
    private const int OwnerId = 1000;

    private static readonly UnixPermissions Regular = new(
        Permission.OwnerRead | Permission.OwnerWrite |
        Permission.GroupRead |
        Permission.OtherRead);

    private static readonly UnixPermissions Executable = new(
        Permission.OwnerRead | Permission.OwnerWrite | Permission.OwnerExec |
        Permission.GroupRead | Permission.GroupExec |
        Permission.OtherRead | Permission.OtherExec);

    public static Task<Result<UnixDirectory>> Apply(IContainer appDir, string mainExecutable)
    {
        return ExecutableFiles.Find(appDir, mainExecutable.TrimStart('/'))
            .MapTry(executables => ToUnixDirectory(appDir, "", "", path => path == "AppRun" || executables.Contains(path)));
    }

    private static UnixDirectory ToUnixDirectory(IContainer directory, string name, string prefix, Func<string, bool> isExecutable)
    {
        return new UnixDirectory(
            name,
            OwnerId,
            Executable,
            directory.Subcontainers.Select(child => ToUnixDirectory(child, child.Name, $"{prefix}{child.Name}/", isExecutable)),
            directory.Resources.Select(file => new UnixFile(file, isExecutable(prefix + file.Name) ? Executable : Regular, OwnerId)));
    }
}
