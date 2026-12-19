using System.Buffers.Binary;
using System.Security.Cryptography;
using CSharpFunctionalExtensions;
using System.Text;
using DotnetPackaging.AppImage.Core;
using FluentAssertions;
using Serilog.Core;
using Zafiro.DivineBytes;
using Path = System.IO.Path;

namespace DotnetPackaging.AppImage.Tests;

public class AppImageOutputTests : IDisposable
{
    private const string GitHubUpdateInformation = "gh-releases-zsync|SuperJMN|Sample|latest|Sample-*-x86_64.AppImage.zsync";
    // Inside the runtime's padding, away from its headers and its .upd_info section
    private const int PackCounterOffset = 0x800;
    private const int DigestOffset = 0x1600;
    private readonly string directory = Directory.CreateTempSubdirectory("appimage-output-").FullName;
    private readonly SyntheticElf runtime = SyntheticElf.Create(64);

    [Fact]
    public async Task PackPublishedProject_embeds_the_update_information()
    {
        var output = Path.Combine(directory, "Sample-1.0.0-x86_64.AppImage");

        var result = await PackPublishedProject(output, MetadataWith(GitHubUpdateInformation));

        result.Should().Succeed();
        (await File.ReadAllBytesAsync(output)).Take(runtime.Bytes.Length)
            .Should().Equal(runtime.WithSectionStartingWith(Encoding.UTF8.GetBytes(GitHubUpdateInformation + "\0")));
    }

    [Fact]
    public async Task PackPublishedProject_writes_a_zsync_file_describing_the_appimage_on_disk()
    {
        var output = Path.Combine(directory, "Sample-1.0.0-x86_64.AppImage");

        var result = await PackPublishedProject(output, MetadataWith(GitHubUpdateInformation), RuntimeThatChangesOnEveryPack());

        result.Should().Succeed();
        var appImage = await File.ReadAllBytesAsync(output);
        appImage.Skip(SyntheticElf.SectionOffset).Take(GitHubUpdateInformation.Length + 1)
            .Should().Equal(Encoding.UTF8.GetBytes(GitHubUpdateInformation + "\0"));
        appImage[DigestOffset..(DigestOffset + 16)].Should().Equal(ExpectedDigest(appImage));
        var headers = ZsyncHeaders(await File.ReadAllBytesAsync(output + ".zsync"));
        headers.Should().Contain(new Dictionary<string, string>
        {
            ["Filename"] = "Sample-1.0.0-x86_64.AppImage",
            ["URL"] = "Sample-1.0.0-x86_64.AppImage",
            ["Length"] = appImage.Length.ToString(),
            ["SHA-1"] = Convert.ToHexStringLower(SHA1.HashData(appImage)),
        });
    }

    [Fact]
    public async Task PackPublishedProject_writes_the_digest_but_no_zsync_file_without_update_information()
    {
        var output = Path.Combine(directory, "Sample-1.0.0-x86_64.AppImage");

        var result = await PackPublishedProject(output, new AppImagePackagerMetadata(), RuntimeThatChangesOnEveryPack());

        result.Should().Succeed();
        var appImage = await File.ReadAllBytesAsync(output);
        appImage[DigestOffset..(DigestOffset + 16)].Should().Equal(ExpectedDigest(appImage));
        Directory.GetFiles(directory).Select(Path.GetFileName).Should().BeEquivalentTo("Sample.csproj", "Sample-1.0.0-x86_64.AppImage");
    }

    public void Dispose()
    {
        Directory.Delete(directory, recursive: true);
    }

    private Task<Result> PackPublishedProject(string output, AppImagePackagerMetadata metadata)
    {
        return PackPublishedProject(output, metadata, new FakeRuntimeProvider(runtime.Bytes));
    }

    private Task<Result> PackPublishedProject(string output, AppImagePackagerMetadata metadata, IRuntimeProvider runtimeProvider)
    {
        var context = ProjectPackagingContext.FromProject(CreateProject(), Logger.None);
        var published = new RootContainer(
            new[] { new Resource("sample-runner", ByteSource.FromBytes(SyntheticElf.Create(64).Bytes)) },
            Enumerable.Empty<INamedContainer>());

        return new AppImagePackager(runtimeProvider)
            .PackPublishedProject(published, context.Value, output, metadata, Logger.None);
    }

    // Packing the AppImage again gives other bytes, so a .zsync made from anything but the file on disk describes another file
    private FakeRuntimeProvider RuntimeThatChangesOnEveryPack()
    {
        var packs = 0;
        return new FakeRuntimeProvider(() =>
        {
            var bytes = SyntheticElf.WithSections(64, (".upd_info", SyntheticElf.SectionOffset, 1024), (".digest_md5", DigestOffset, 16)).Bytes;
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(PackCounterOffset), ++packs);
            return bytes;
        });
    }

    // For this runtime appimagetool retains the previous 4 KiB block's bytes in the digest slot and past EOF.
    private static byte[] ExpectedDigest(byte[] appImage)
    {
        var input = new byte[(appImage.Length + 4095) / 4096 * 4096];
        appImage.CopyTo(input, 0);
        Array.Copy(input, DigestOffset - 4096, input, DigestOffset, 16);
        Array.Copy(input, appImage.Length - 4096, input, appImage.Length, input.Length - appImage.Length);
        return MD5.HashData(input);
    }

    private string CreateProject()
    {
        var projectPath = Path.Combine(directory, "Sample.csproj");
        File.WriteAllText(projectPath, """
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <OutputType>Exe</OutputType>
    <AssemblyName>sample-runner</AssemblyName>
    <Product>Sample</Product>
    <Version>1.0.0</Version>
  </PropertyGroup>
</Project>
""");
        return projectPath;
    }

    private static AppImagePackagerMetadata MetadataWith(string updateInformation)
    {
        var metadata = new AppImagePackagerMetadata();
        metadata.AppImageOptions.UpdateInformation = UpdateInformation.Parse(updateInformation).Value;
        return metadata;
    }

    // The header lines of a .zsync file, which end at the first empty line
    private static Dictionary<string, string> ZsyncHeaders(byte[] zsync)
    {
        var text = Encoding.UTF8.GetString(zsync);
        return text[..text.IndexOf("\n\n", StringComparison.Ordinal)]
            .Split('\n')
            .Select(line => line.Split(": ", 2))
            .ToDictionary(pair => pair[0], pair => pair[1]);
    }
}
