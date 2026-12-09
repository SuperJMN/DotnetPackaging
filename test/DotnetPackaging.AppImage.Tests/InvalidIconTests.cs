using CSharpFunctionalExtensions;
using FluentAssertions;
using Zafiro.DivineBytes;

namespace DotnetPackaging.AppImage.Tests;

public class InvalidIconTests
{
    [Fact]
    public async Task Loading_an_icon_from_bytes_that_are_not_an_image_fails()
    {
        var result = await Icon.FromByteSource(ByteSource.FromString("not an image"));

        result.Should().Fail();
    }

    [Fact]
    public async Task Metadata_is_created_without_icon_when_the_discovered_icon_is_not_an_image()
    {
        var root = CreateApplicationRoot(new Dictionary<string, IByteSource>
        {
            ["SampleApp"] = ByteSource.FromBytes(CreateElfBytes()),
            ["icon.png"] = ByteSource.FromString("not an image"),
        });
        var executable = root.ResourcesWithPathsRecursive().Single(resource => resource.Name == "SampleApp");

        var metadata = await BuildUtils.CreateMetadata(
            new FromDirectoryOptions(),
            root,
            Architecture.X64,
            executable,
            isTerminal: false,
            containerName: Maybe<string>.None);

        metadata.Icon.Should().HaveNoValue();
    }

    private static RootContainer CreateApplicationRoot(Dictionary<string, IByteSource> files)
    {
        var rootResult = files.ToRootContainer();
        rootResult.Should().Succeed();
        return rootResult.Value;
    }

    private static byte[] CreateElfBytes()
    {
        var bytes = new byte[32];
        bytes[0] = 0x7F;
        bytes[1] = (byte)'E';
        bytes[2] = (byte)'L';
        bytes[3] = (byte)'F';

        var executableType = BitConverter.GetBytes((short)2);
        Array.Copy(executableType, 0, bytes, 16, executableType.Length);

        return bytes;
    }
}
