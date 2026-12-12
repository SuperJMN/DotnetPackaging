using CSharpFunctionalExtensions;
using DotnetPackaging;
using Zafiro.DivineBytes;

namespace DotnetPackaging.Deb.Tests;

public class DebControlDescriptionTests
{
    [Fact]
    public async Task Control_description_falls_back_to_the_application_name_when_none_is_supplied()
    {
        var fields = await PackAndReadControlFields(new FromDirectoryOptions().WithName("Sample App"));

        fields.Should().ContainKey("Description").WhoseValue.Should().Be("Sample App");
    }

    [Fact]
    public async Task Control_description_uses_the_supplied_description()
    {
        var fields = await PackAndReadControlFields(new FromDirectoryOptions()
            .WithName("Sample App")
            .WithDescription("Sample package for tests"));

        fields.Should().ContainKey("Description").WhoseValue.Should().Be("Sample package for tests");
    }

    private static async Task<IDictionary<string, string>> PackAndReadControlFields(FromDirectoryOptions options)
    {
        var root = new Dictionary<string, IByteSource>
        {
            ["sample-app"] = ByteSource.FromBytes(CreateElfStub()),
        }.ToRootContainer();
        root.IsSuccess.Should().BeTrue(root.IsFailure ? root.Error : string.Empty);

        var package = await new DebPackager().Pack(root.Value, options);

        package.IsSuccess.Should().BeTrue(package.IsFailure ? package.Error : string.Empty);
        var bytes = (await package.Value.ReadAll()).Value;
        var controlTar = TarArchiveReader.ReadEntries(ArArchiveReader.Read(bytes).Single(entry => entry.Name == "control.tar").Data);
        var control = Encoding.UTF8.GetString(controlTar.Single(entry => entry.Name == "control").Data);

        return control
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split(": ", 2, StringSplitOptions.None))
            .Where(parts => parts.Length == 2)
            .ToDictionary(parts => parts[0], parts => parts[1], StringComparer.OrdinalIgnoreCase);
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
