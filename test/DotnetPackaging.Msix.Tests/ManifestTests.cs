using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography.Pkcs;
using System.Text;
using System.Xml.Linq;
using CSharpFunctionalExtensions;
using DotnetPackaging.Msix;
using DotnetPackaging.Msix.Core.Manifest;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;
using Zafiro.DivineBytes;
using File = System.IO.File;
using Path = System.IO.Path;

namespace MsixPackaging.Tests;

/// <summary>
/// What the manifest of a package says about the application, and what the Store requires of it.
/// </summary>
public class ManifestTests
{
    private const ushort X86 = 0x014C;
    private const ushort X64 = 0x8664;
    private const ushort Arm64 = 0xAA64;

    [Fact]
    public async Task Manifest_starts_the_only_executable_of_the_directory()
    {
        var manifest = await PackedManifest(Files(Exe("Real.exe"), Exe("createdump.exe")), new AppManifestMetadata());

        Assert.Equal("Real.exe", Attribute(manifest, "Application", "Executable"));
    }

    [Fact]
    public async Task Several_executables_need_a_choice()
    {
        var result = await Pack(Files(Exe("One.exe"), Exe("Two.exe")), new AppManifestMetadata());

        Assert.True(result.IsFailure);
        Assert.Contains("One.exe, Two.exe", result.Error);
    }

    [Fact]
    public async Task Missing_executable_is_an_error()
    {
        var result = await Pack(Files(Exe("Real.exe")), new AppManifestMetadata { Executable = "Other.exe" });

        Assert.True(result.IsFailure);
        Assert.Contains("Other.exe", result.Error);
        Assert.Contains("Real.exe", result.Error);
    }

    [Theory]
    [InlineData(X64, "x64")]
    [InlineData(X86, "x86")]
    [InlineData(Arm64, "arm64")]
    public async Task Architecture_is_the_one_of_the_executable(ushort machine, string expected)
    {
        var manifest = await PackedManifest(Files(Exe("Real.exe", machine)), new AppManifestMetadata());

        Assert.Equal(expected, Attribute(manifest, "Identity", "ProcessorArchitecture"));
    }

    [Theory]
    [InlineData("1.2", "1.2.0.0")]
    [InlineData("1.2.3", "1.2.3.0")]
    [InlineData("1.2.3.4", "1.2.3.4")]
    public async Task Version_has_four_numbers(string version, string expected)
    {
        var manifest = await PackedManifest(Files(Exe("Real.exe")), new AppManifestMetadata { Version = version });

        Assert.Equal(expected, Attribute(manifest, "Identity", "Version"));
    }

    [Theory]
    [InlineData("1.2.3-beta")]
    [InlineData("1.2.3.4.5")]
    [InlineData("1.70000")]
    public async Task Version_that_windows_does_not_accept_is_an_error(string version)
    {
        var result = await Pack(Files(Exe("Real.exe")), new AppManifestMetadata { Version = version });

        Assert.True(result.IsFailure);
        Assert.Contains(version, result.Error);
    }

    [Fact]
    public async Task Manifest_of_the_directory_is_kept()
    {
        var own = OwnManifest("CN=Owner");
        var files = Files(Exe("Real.exe"), new Resource("AppxManifest.xml", ByteSource.FromString(own)));

        var result = await Pack(files, new AppManifestMetadata { Name = "Another.Name" }, new SigningOptions());

        using var zip = Open(result);
        Assert.Equal(own, Encoding.UTF8.GetString(Read(zip, "AppxManifest.xml")));
        Assert.Null(zip.GetEntry("Assets/StoreLogo.png"));
        var signature = new SignedCms();
        signature.Decode(Read(zip, "AppxSignature.p7x")[4..]);
        Assert.Equal("CN=Owner", signature.SignerInfos[0].Certificate!.Subject);
    }

    [Fact]
    public async Task Certificate_must_be_of_the_publisher_that_the_manifest_of_the_directory_names()
    {
        var files = Files(Exe("Real.exe"), new Resource("AppxManifest.xml", ByteSource.FromString(OwnManifest("CN=Owner"))));

        var result = await Pack(files, Maybe<AppManifestMetadata>.None, new SigningOptions { PublisherCN = "CN=Somebody Else" });

        Assert.True(result.IsFailure);
        Assert.Contains("CN=Owner", result.Error);
    }

    [Fact]
    public async Task Store_accepts_a_complete_package()
    {
        var result = await PackForStore(_ => { });

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error : "");
    }

    public static TheoryData<string, Action<AppManifestMetadata>> StoreProblems => new()
    {
        { "--appId", metadata => metadata.Name = new AppManifestMetadata().Name },
        { "--appId", metadata => metadata.Name = "Not valid" },
        { "--publisher)", metadata => metadata.Publisher = AppManifestMetadata.DevelopmentPublisher },
        { "--publisher-display-name", metadata => metadata.PublisherDisplayName = "11111111-2222-3333-4444-555555555555" },
        { "--application-name", metadata => metadata.DisplayName = new AppManifestMetadata().DisplayName },
        { "--version", metadata => metadata.Version = "1.2.3.4" },
        { "--version", metadata => metadata.Version = "0.1.0.0" },
        { "x-generate", metadata => metadata.Languages = ["x-generate"] }
    };

    [Theory]
    [MemberData(nameof(StoreProblems))]
    public async Task Store_rejects_what_partner_center_would(string expected, Action<AppManifestMetadata> change)
    {
        var result = await PackForStore(change);

        Assert.True(result.IsFailure);
        Assert.Contains(expected, result.Error);
        Assert.Single(result.Error.Split('\n').Skip(1));
    }

    [Fact]
    public async Task Store_rejects_placeholder_images()
    {
        var result = await PackForStore(_ => { }, Maybe<byte[]>.None);

        Assert.True(result.IsFailure);
        Assert.Contains("--icon", result.Error);
    }

    [Fact]
    public async Task Store_requirements_also_apply_to_the_manifest_of_the_directory()
    {
        var files = Files(Exe("Real.exe"), new Resource("AppxManifest.xml", ByteSource.FromString(OwnManifest("CN=Owner", "Missing.exe"))));

        var result = await new MsixPackager { ForStore = true }.Pack(files, Maybe<AppManifestMetadata>.None);

        Assert.True(result.IsFailure);
        Assert.Contains("Missing.exe", result.Error);
        Assert.Contains("--version", result.Error);
    }

    [Fact]
    public async Task Project_provides_the_executable_and_its_architecture()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var project = Path.Combine(folder.FullName, "Sample.csproj");
            await File.WriteAllTextAsync(project, """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <OutputType>Exe</OutputType>
                    <TargetFramework>net10.0</TargetFramework>
                    <AssemblyName>Real</AssemblyName>
                  </PropertyGroup>
                  <ItemGroup>
                    <None Include="Helper.exe" CopyToPublishDirectory="Always" />
                  </ItemGroup>
                </Project>
                """);
            await File.WriteAllTextAsync(Path.Combine(folder.FullName, "Program.cs"), "System.Console.WriteLine(42);");
            await File.WriteAllTextAsync(Path.Combine(folder.FullName, "Helper.exe"), "");
            var output = Path.Combine(folder.FullName, "Sample.msix");

            var result = await new MsixPackager().PackProject(project, output, _ => { }, publish => publish.Rid = "win-arm64");

            Assert.True(result.IsSuccess, result.IsFailure ? result.Error : "");
            using var zip = ZipFile.OpenRead(output);
            var manifest = XDocument.Load(zip.GetEntry("AppxManifest.xml")!.Open());
            Assert.Equal("Real.exe", Attribute(manifest, "Application", "Executable"));
            Assert.Equal("arm64", Attribute(manifest, "Identity", "ProcessorArchitecture"));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private static Task<Result<IByteSource>> PackForStore(Action<AppManifestMetadata> change) => PackForStore(change, Icon());

    private static Task<Result<IByteSource>> PackForStore(Action<AppManifestMetadata> change, Maybe<byte[]> icon)
    {
        var metadata = new AppManifestMetadata
        {
            Name = "12345Publisher.App",
            Publisher = "CN=11111111-2222-3333-4444-555555555555",
            PublisherDisplayName = "Publisher",
            DisplayName = "Reserved name",
            Version = "1.2.3.0"
        };
        change(metadata);
        return new MsixPackager { ForStore = true }.Pack(Files(Exe("Real.exe")), metadata, sourceIcon: icon);
    }

    private static Task<Result<IByteSource>> Pack(IContainer files, Maybe<AppManifestMetadata> metadata, Maybe<SigningOptions> signing = default) =>
        new MsixPackager().Pack(files, metadata, signing);

    private static async Task<XDocument> PackedManifest(IContainer files, AppManifestMetadata metadata)
    {
        using var zip = Open(await Pack(files, metadata));
        return XDocument.Load(new MemoryStream(Read(zip, "AppxManifest.xml")));
    }

    private static ZipArchive Open(Result<IByteSource> package)
    {
        Assert.True(package.IsSuccess, package.IsFailure ? package.Error : "");
        var content = new MemoryStream();
        package.Value.WriteTo(content).GetAwaiter().GetResult();
        return new ZipArchive(content);
    }

    private static byte[] Read(ZipArchive zip, string name)
    {
        using var stream = zip.GetEntry(name)!.Open();
        using var content = new MemoryStream();
        stream.CopyTo(content);
        return content.ToArray();
    }

    private static string? Attribute(XDocument manifest, string element, string name) =>
        manifest.Descendants().Single(candidate => candidate.Name.LocalName == element).Attribute(name)?.Value;

    private static RootContainer Files(params INamedByteSource[] files) => new(files, []);

    private static Resource Exe(string name, ushort machine = X64)
    {
        var content = File.ReadAllBytes("TestFiles/ValidExe/Contents/HelloWorld.exe");
        var header = BinaryPrimitives.ReadInt32LittleEndian(content.AsSpan(0x3C));
        BinaryPrimitives.WriteUInt16LittleEndian(content.AsSpan(header + 4), machine);
        return new Resource(name, ByteSource.FromBytes(content));
    }

    private static byte[] Icon()
    {
        using var image = new Image<Rgba32>(256, 256);
        using var stream = new MemoryStream();
        image.SaveAsPng(stream);
        return stream.ToArray();
    }

    private static string OwnManifest(string publisher, string executable = "Real.exe") => $"""
        <Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10">
          <Identity Name="Own.App" Publisher="{publisher}" Version="3.2.1.5" ProcessorArchitecture="x64" />
          <Applications><Application Id="App" Executable="{executable}" EntryPoint="Windows.FullTrustApplication" /></Applications>
        </Package>
        """;
}
