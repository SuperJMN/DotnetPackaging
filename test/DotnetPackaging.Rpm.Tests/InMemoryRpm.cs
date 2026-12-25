using CSharpFunctionalExtensions;
using DotnetPackaging;
using DotnetPackaging.Rpm;
using Zafiro.DivineBytes;

namespace DotnetPackaging.Rpm.Tests;

internal static class InMemoryRpm
{
    public static async Task<RpmArchive> Pack(FromDirectoryOptions options, bool withIcon = false, string executableName = "sample-app", params (string Path, string Content)[] scripts)
    {
        var files = new Dictionary<string, IByteSource>
        {
            [executableName] = ByteSource.FromBytes(CreateElfStub()),
        };
        if (withIcon)
        {
            files["icon.svg"] = ByteSource.FromString("<svg xmlns=\"http://www.w3.org/2000/svg\"/>");
        }

        foreach (var (path, content) in scripts)
        {
            files[path] = ByteSource.FromString(content);
        }

        var root = files.ToRootContainer();
        root.IsSuccess.Should().BeTrue(root.IsFailure ? root.Error : string.Empty);

        var package = await new RpmPackager().Pack(root.Value, options.WithExecutableName(executableName));

        package.IsSuccess.Should().BeTrue(package.IsFailure ? package.Error : string.Empty);
        var bytes = (await package.Value.ReadAll()).Value;
        return RpmArchiveReader.Read(bytes);
    }

    private static byte[] CreateElfStub()
    {
        var bytes = new byte[64];
        bytes[0] = 0x7F;
        bytes[1] = (byte)'E';
        bytes[2] = (byte)'L';
        bytes[3] = (byte)'F';
        bytes[4] = 2; // 64-bit
        bytes[5] = 1; // Little endian
        BitConverter.GetBytes((ushort)2).CopyTo(bytes, 16); // ET_EXEC
        BitConverter.GetBytes((ushort)0x3E).CopyTo(bytes, 18); // x86_64
        return bytes;
    }
}
