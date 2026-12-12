using System.IO.Compression;
using System.Text;
using CSharpFunctionalExtensions;
using DotnetPackaging.Exe.Metadata;
using FluentAssertions;
using Xunit;
using Zafiro.DivineBytes;

namespace DotnetPackaging.Exe.Tests;

public class SimpleExePackerTests
{
    [Fact]
    public async Task Payload_should_be_readable_without_disk_intermediates()
    {
        var metadata = new InstallerMetadata("com.test.memory", "Memory Test", "1.0.0", "Vendor", ExecutableName: "App.exe");
        var containerResult = new Dictionary<string, IByteSource>
        {
            ["App.exe"] = ByteSource.FromString("App content"),
            ["data/config.json"] = ByteSource.FromString("{\"enabled\":true}")
        }.ToRootContainer();

        containerResult.IsSuccess.Should().BeTrue(containerResult.IsFailure ? containerResult.Error : string.Empty);

        var stubBytes = new byte[] { 1, 2, 3, 4 };
        var stub = ByteSource.FromBytes(stubBytes);
        var buildResult = await SimpleExePacker.Build(stub, containerResult.Value, metadata, Maybe<IByteSource>.None);
        buildResult.IsSuccess.Should().BeTrue(buildResult.IsFailure ? buildResult.Error : string.Empty);
        buildResult.Value.Installer.KnownLength().HasValue.Should().BeTrue();

        await using var stream = new MemoryStream((await buildResult.Value.Installer.ReadAll()).Value);
        var payloadBytesMaybe = ExtractPayloadBytes(stream);
        payloadBytesMaybe.HasValue.Should().BeTrue();
        var payloadBytes = payloadBytesMaybe.Value;

        using var archive = new ZipArchive(new MemoryStream(payloadBytes), ZipArchiveMode.Read, leaveOpen: false);
        archive.GetEntry("Support/Uninstaller.exe").Should().BeNull("unsigned installers create the slim uninstaller from themselves instead of duplicating the stub");

        var appEntry = archive.GetEntry("Content/App.exe");
        appEntry.Should().NotBeNull();
        using (var entryStream = appEntry!.Open())
        using (var reader = new StreamReader(entryStream))
        {
            (await reader.ReadToEndAsync()).Should().Be("App content");
        }

        var metadataEntry = archive.GetEntry("metadata.json");
        metadataEntry.Should().NotBeNull();
        using (var entryStream = metadataEntry!.Open())
        using (var reader = new StreamReader(entryStream))
        {
            var serialized = await reader.ReadToEndAsync();
            serialized.Should().Contain("Memory Test");
        }

        // Uninstaller itself should only carry metadata.json, not another nested copy of the stub
        await using var uninstallerStream = new MemoryStream((await buildResult.Value.Uninstaller.ReadAll()).Value);
        var uninstallerPayload = ExtractPayloadBytes(uninstallerStream);
        uninstallerPayload.HasValue.Should().BeTrue();
        using var uninstallerArchive = new ZipArchive(new MemoryStream(uninstallerPayload.Value), ZipArchiveMode.Read, leaveOpen: false);
        uninstallerArchive.GetEntry("metadata.json").Should().NotBeNull();
        uninstallerArchive.GetEntry("Support/Uninstaller.exe").Should().BeNull();
    }

    private static Maybe<(long Start, long Length)> FindPayloadInfo(Stream stream)
    {
        var searchWindow = 4096;
        if (stream.Length < searchWindow) searchWindow = (int)stream.Length;

        var buffer = new byte[searchWindow];
        stream.Seek(-searchWindow, SeekOrigin.End);
        var bytesRead = stream.Read(buffer, 0, searchWindow);

        var magicBytes = Encoding.ASCII.GetBytes("DPACKEXE1");
        var magicPos = -1;
        for (int i = bytesRead - magicBytes.Length; i >= 0; i--)
        {
            bool match = true;
            for (int j = 0; j < magicBytes.Length; j++)
            {
                if (buffer[i + j] != magicBytes[j])
                {
                    match = false;
                    break;
                }
            }
            if (match)
            {
                magicPos = i;
                break;
            }
        }

        if (magicPos == -1) return Maybe<(long, long)>.None;

        var footerStartInFile = stream.Length - bytesRead + magicPos;
        var lengthPos = footerStartInFile - 8;

        stream.Seek(lengthPos, SeekOrigin.Begin);
        var reader = new BinaryReader(stream, Encoding.UTF8, true);
        var payloadLen = reader.ReadInt64();

        return (lengthPos - payloadLen, payloadLen);
    }

    private static Maybe<byte[]> ExtractPayloadBytes(Stream stream)
    {
        var info = FindPayloadInfo(stream);
        if (info.HasNoValue)
        {
            return Maybe<byte[]>.None;
        }

        var (start, length) = info.Value;
        stream.Seek(start, SeekOrigin.Begin);
        var buffer = new byte[length];
        stream.ReadExactly(buffer);
        return Maybe<byte[]>.From(buffer);
    }
}
