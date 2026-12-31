using CSharpFunctionalExtensions;
using DotnetPackaging;
using Serilog;
using Zafiro.DivineBytes;

namespace DotnetPackaging.Deb.Tests;

internal static class InMemoryDeb
{
    public static async Task<IReadOnlyList<ArEntry>> Pack(
        FromDirectoryOptions options,
        bool withIcon = false,
        string executableName = "sample-app",
        ILogger? logger = null)
    {
        var package = await new DebPackager().Pack(CreateRoot(executableName, withIcon), options, logger);

        package.IsSuccess.Should().BeTrue(package.IsFailure ? package.Error : string.Empty);
        return ArArchiveReader.Read((await package.Value.ReadAll()).Value);
    }

    public static IContainer CreateRoot(string executableName = "sample-app", bool withIcon = false)
    {
        var files = new Dictionary<string, IByteSource>
        {
            [executableName] = ByteSource.FromBytes(CreateElfStub()),
        };
        if (withIcon)
        {
            files["icon.svg"] = ByteSource.FromString("<svg xmlns=\"http://www.w3.org/2000/svg\"/>");
        }

        var root = files.ToRootContainer();
        root.IsSuccess.Should().BeTrue(root.IsFailure ? root.Error : string.Empty);
        return root.Value;
    }

    public static IReadOnlyList<TarEntryInfo> Tar(IReadOnlyList<ArEntry> deb, string member)
    {
        return TarArchiveReader.ReadCompressedEntries(deb.Single(entry => entry.Name == member).Data);
    }

    public static async Task<IDictionary<string, string>> ControlFields(FromDirectoryOptions options)
    {
        var controlTar = Tar(await Pack(options), "control.tar.gz");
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
