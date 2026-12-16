using Zafiro.DivineBytes;

namespace DotnetPackaging.AppImage.Tests;

internal static class TestMetadata
{
    public static PackageMetadata Create(string id, string name, string package)
    {
        return new PackageMetadata(name, Architecture.X64, false, package, "1.0.0")
        {
            Id = id,
            Name = name,
            Architecture = Architecture.X64,
            Package = package,
            Version = "1.0.0",
            ModificationTime = DateTimeOffset.UnixEpoch
        };
    }

    // The application directories of these tests hold their executable as the first file of the root
    public static INamedByteSourceWithPath Executable(IContainer root)
    {
        return root.ResourcesWithPathsRecursive().First();
    }
}
