using CSharpFunctionalExtensions;
using DotnetPackaging;
using DotnetPackaging.Rpm;
using Zafiro.DivineBytes;

namespace DotnetPackaging.Rpm.Tests;

public class RpmDescriptionTests
{
    [Fact]
    public async Task Summary_and_description_fall_back_to_the_application_name_when_none_is_supplied()
    {
        var header = await PackAndReadHeader(new FromDirectoryOptions().WithName("Sample App"));

        header.GetStringArray(RpmTestTags.Summary).Should().ContainSingle().Which.Should().Be("Sample App");
        header.GetStringArray(RpmTestTags.Description).Should().ContainSingle().Which.Should().Be("Sample App");
    }

    private static async Task<RpmHeader> PackAndReadHeader(FromDirectoryOptions options)
    {
        var root = new Dictionary<string, IByteSource>
        {
            ["sample-app"] = ByteSource.FromBytes(CreateElfStub()),
        }.ToRootContainer();
        root.IsSuccess.Should().BeTrue(root.IsFailure ? root.Error : string.Empty);

        var package = await new RpmPackager().Pack(root.Value, options.WithExecutableName("sample-app"));

        package.IsSuccess.Should().BeTrue(package.IsFailure ? package.Error : string.Empty);
        var bytes = (await package.Value.ReadAll()).Value;
        return RpmArchiveReader.Read(bytes).Header;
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
