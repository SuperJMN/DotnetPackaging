using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using DotnetPackaging;
using DotnetPackaging.Arch;
using FluentAssertions;
using SharpCompress.Compressors.ZStandard;
using System.IO.Abstractions;
using Xunit;
using Zafiro.DivineBytes;
using Zafiro.DivineBytes.System.IO;
using IOPath = System.IO.Path;

namespace DotnetPackaging.Arch.Tests;

public class ArchPackagerTests
{
    [Fact]
    public async Task Desktop_mtree_matches_every_archived_directory_and_file()
    {
        var archive = await BuildArchive(withIcon: true);

        AssertMtree(archive);
    }

    [Fact]
    public async Task Service_mtree_includes_the_install_hook_and_unit()
    {
        var archive = await BuildArchive(options => options.WithService());

        AssertMtree(archive);
    }

    [Fact]
    public async Task Only_programs_can_be_executed()
    {
        var archive = await BuildArchive(script: "helper.sh");

        ModeOf("opt/sample/sample").Should().Be(Convert.ToInt32("755", 8));
        ModeOf("opt/sample/sub/helper.sh").Should().Be(Convert.ToInt32("755", 8));
        ModeOf("opt/sample/sub/payload.bin").Should().Be(Convert.ToInt32("644", 8));

        int ModeOf(string name) => archive.Single(entry => entry.Name == name).Mode;
    }

    [Fact]
    public async Task Mtree_escapes_special_utf8_path_bytes_and_hashes_empty_files()
    {
        var archive = await BuildArchive(dataName: "é #=data.txt");

        ReadMtree(archive).Should().Contain(@"./opt/sample/sub/\303\251\040\043\075data.txt type=file mode=644 time=1700000000 size=0"
            + " md5digest=d41d8cd98f00b204e9800998ecf8427e sha256digest=e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855");
    }

    [Fact]
    public async Task Package_contains_owned_directories_and_expected_files()
    {
        var archive = await BuildArchive();
        var names = archive.Select(entry => entry.Name).ToList();

        names.Should().Contain(".PKGINFO");
        names.Should().Contain("opt/sample/sample");
        names.Should().Contain("usr/bin/sample");
        names.Should().Contain("usr/share/applications/com.sample.desktop");
        names.Should().Contain("usr/share/metainfo/com.sample.metainfo.xml");

        var expectedDirectories = new[]
        {
            "opt",
            "opt/sample",
            "opt/sample/sub",
            "usr",
            "usr/bin",
            "usr/share",
            "usr/share/applications",
            "usr/share/metainfo",
        };
        foreach (var path in expectedDirectories)
        {
            archive.Should().Contain(entry =>
                entry.Name == path
                && entry.Type == TarEntryType.Directory
                && entry.Mode == Convert.ToInt32(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                    | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
                    | UnixFileMode.OtherRead | UnixFileMode.OtherExecute));
        }
    }

    [Theory]
    [InlineData("1.0.0", "1.0.0-1")]
    [InlineData("1.0.0-beta", "1.0.0beta-1")]
    [InlineData("1.0.0-beta.2", "1.0.0beta.2-1")]
    [InlineData("1.0.0-rc.1", "1.0.0rc.1-1")]
    [InlineData("1.0.0-1", "1.0.0A1-1")]
    [InlineData("1.0.0-0.3.7", "1.0.0A0.3.7-1")]
    [InlineData("1.0.0-x-y.z", "1.0.0x.y.z-1")]
    [InlineData("1.0.0+build.5", "1.0.0-1")]
    [InlineData("1.0.0-1+build.5", "1.0.0A1-1")]
    public async Task Package_version_keeps_prereleases_before_their_release(string version, string expectedPkgver)
    {
        var archive = await BuildArchive(options => options.WithVersion(version));
        var pkgInfo = archive.Single(entry => entry.Name == ".PKGINFO").Text;

        pkgInfo.Should().Contain($"pkgver = {expectedPkgver}\n");
    }

    [Fact]
    public async Task Package_metadata_omits_placeholders()
    {
        var archive = await BuildArchive();
        var pkgInfo = archive.Single(entry => entry.Name == ".PKGINFO").Text;

        pkgInfo.Should().Contain("pkgname = sample");
        pkgInfo.Should().Contain("arch = x86_64");
        pkgInfo.Should().Contain("license = LicenseRef-custom");
        pkgInfo.Should().NotContain("url =");
        pkgInfo.Should().NotContain("packager =");
    }

    [Fact]
    public async Task Package_metadata_includes_supplied_url_license_and_maintainer()
    {
        var archive = await BuildArchive(options => options
            .WithUrl(new Uri("https://example.com"))
            .WithLicense("Apache-2.0")
            .WithMaintainer("Sample Maintainer <sample@example.com>"));
        var pkgInfo = archive.Single(entry => entry.Name == ".PKGINFO").Text;

        pkgInfo.Should().Contain("url = https://example.com/");
        pkgInfo.Should().Contain("packager = Sample Maintainer <sample@example.com>");
        pkgInfo.Should().Contain("license = Apache-2.0");
    }

    [Fact]
    public async Task Appstream_metadata_without_descriptions_falls_back_to_the_name_and_omits_placeholders()
    {
        var archive = await BuildArchive();
        var metainfo = archive.Single(entry => entry.Name == "usr/share/metainfo/com.sample.metainfo.xml").Text;

        metainfo.Should().Contain("<summary>Sample</summary>");
        metainfo.Should().NotContain("<description>");
        metainfo.Should().NotContain("<url");
        metainfo.Should().NotContain("No value");
    }

    [Fact]
    public async Task Appstream_metadata_includes_the_supplied_summary_and_description()
    {
        var archive = await BuildArchive(options => options
            .WithSummary("Sample summary")
            .WithDescription("Sample long description"));
        var metainfo = archive.Single(entry => entry.Name == "usr/share/metainfo/com.sample.metainfo.xml").Text;

        metainfo.Should().Contain("<summary>Sample summary</summary>");
        metainfo.Should().Contain("<p>Sample long description</p>");
    }

    [Fact]
    public async Task Appstream_metadata_contains_the_supplied_options()
    {
        var archive = await BuildArchive(options => options.From(new Options
        {
            Id = "io.github.example.Sample",
            License = "Apache-2.0",
            Vendor = "Example Co.",
            ScreenshotUrls = new[]
            {
                new Uri("https://example.com/main%20window.png"),
                new Uri("https://example.com/settings.png"),
            },
        }));

        archive.Should().Contain(entry => entry.Name == "usr/share/applications/io.github.example.Sample.desktop");
        var component = XElement.Parse(archive.Single(entry => entry.Name == "usr/share/metainfo/io.github.example.Sample.metainfo.xml").Text!);
        component.Element("id")!.Value.Should().Be("io.github.example.Sample");
        component.Element("launchable")!.Value.Should().Be("io.github.example.Sample.desktop");
        component.Element("provides")!.Element("id")!.Value.Should().Be("io.github.example.Sample.desktop");
        component.Element("project_license")!.Value.Should().Be("Apache-2.0");
        component.Element("developer_name")!.Value.Should().Be("Example Co.");
        component.Element("screenshots")!.ToString(SaveOptions.DisableFormatting).Should().Be(
            "<screenshots>"
            + "<screenshot type=\"default\"><image>https://example.com/main%20window.png</image></screenshot>"
            + "<screenshot><image>https://example.com/settings.png</image></screenshot>"
            + "</screenshots>");
    }

    [Fact]
    public async Task Appstream_metadata_omits_the_optional_elements_that_were_not_supplied()
    {
        var archive = await BuildArchive();

        var component = XElement.Parse(archive.Single(entry => entry.Name == "usr/share/metainfo/com.sample.metainfo.xml").Text!);
        component.Elements().Select(element => element.Name.LocalName)
            .Should().Equal("id", "metadata_license", "name", "summary", "launchable", "provides");
    }

    [Fact]
    public async Task Desktop_entry_is_utf8_and_has_no_appimage_keys()
    {
        var archive = await BuildArchive(options => options
            .WithName("Calculadora Científica")
            .WithPackage("calculadora")
            .WithId("io.github.example.calculadora")
            .WithVersion("1.2.3")
            .WithComment("Cálculo rápido")
            .WithCategories(new Categories(MainCategory.Office, AdditionalCategory.Finance))
            .WithKeywords(["cálculo", "math"])
            .WithVendor("Ñandú Labs")
            .WithExecutableName("sample"), withIcon: true);

        archive.Single(entry => entry.Name == "usr/share/applications/io.github.example.calculadora.desktop").Text
            .Should().Be(
                "[Desktop Entry]\n"
                + "Type=Application\n"
                + "Name=Calculadora Científica\n"
                + "Comment=Cálculo rápido\n"
                + "Icon=calculadora\n"
                + "Exec=\"/opt/calculadora/sample\"\n"
                + "Terminal=false\n"
                + "Categories=Office;Finance;\n"
                + "Keywords=cálculo;math;\n"
                + "StartupWMClass=sample\n"
                + "X-Developer-Name=Ñandú Labs\n");
    }

    [Fact]
    public async Task Desktop_entry_without_categories_or_icon_declares_utility_and_no_icon()
    {
        var archive = await BuildArchive();

        archive.Single(entry => entry.Name == "usr/share/applications/com.sample.desktop").Text
            .Should().Be(
                "[Desktop Entry]\n"
                + "Type=Application\n"
                + "Name=Sample\n"
                + "Exec=\"/opt/sample/sample\"\n"
                + "Terminal=false\n"
                + "Categories=Utility;\n"
                + "StartupWMClass=sample\n");
    }

    [Fact]
    public async Task Service_package_contains_unit_and_install_hook()
    {
        var archive = await BuildArchive(options => options.WithService());

        archive.Should().Contain(entry => entry.Name == ".INSTALL");
        archive.Should().Contain(entry => entry.Name == "usr/lib/systemd/system/sample.service");
        archive.Should().NotContain(entry => entry.Name.StartsWith("usr/share/applications"));
        archive.Should().NotContain(entry => entry.Name.StartsWith("usr/share/metainfo"));
        archive.Single(entry => entry.Name == ".INSTALL").Text.Should().Contain("systemctl enable sample.service");
    }

    private static void AssertMtree(IReadOnlyList<ArchiveEntry> archive)
    {
        archive.TakeWhile(e => e.Name.StartsWith('.')).Should().Contain(e => e.Name == ".MTREE");
        var lines = ReadMtree(archive).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        lines.Take(2).Should().Equal("#mtree", "/set uid=0 gid=0");

        var entries = archive.Where(e => e.Name != ".MTREE");
        var directories = entries.Where(e => e.Type == TarEntryType.Directory)
            .Select(e => $"./{e.Name} type=dir mode={Convert.ToString(e.Mode, 8)} time=1700000000");
        var files = entries.Where(e => e.Type == TarEntryType.RegularFile)
            .Select(e => $"./{e.Name} type=file mode={Convert.ToString(e.Mode, 8)} time=1700000000 size={e.Bytes.Length}"
                         + $" md5digest={Convert.ToHexStringLower(MD5.HashData(e.Bytes))}"
                         + $" sha256digest={Convert.ToHexStringLower(SHA256.HashData(e.Bytes))}");
        lines.Skip(2).Should().BeEquivalentTo(directories.Concat(files));
    }

    private static string ReadMtree(IReadOnlyList<ArchiveEntry> archive)
    {
        var entry = archive.Single(e => e.Name == ".MTREE");
        using var gzip = new GZipStream(new MemoryStream(entry.Bytes), CompressionMode.Decompress);
        using var reader = new StreamReader(gzip, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: false);
        return reader.ReadToEnd();
    }

    private static async Task<IReadOnlyList<ArchiveEntry>> BuildArchive(
        Action<FromDirectoryOptions>? configure = null,
        bool withIcon = false,
        string dataName = "data.txt",
        string? script = null)
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var nested = Directory.CreateDirectory(IOPath.Combine(directory.FullName, "sub"));
            await File.WriteAllTextAsync(IOPath.Combine(directory.FullName, "sample"), "#!/bin/sh\n");
            await File.WriteAllBytesAsync(IOPath.Combine(nested.FullName, "payload.bin"), [0xff, 0x00, 0x80]);
            await File.WriteAllBytesAsync(IOPath.Combine(nested.FullName, dataName), []);
            if (script is not null)
                await File.WriteAllTextAsync(IOPath.Combine(nested.FullName, script), "#!/bin/sh\n");
            if (withIcon)
                await File.WriteAllTextAsync(IOPath.Combine(directory.FullName, "icon.svg"), "<svg xmlns=\"http://www.w3.org/2000/svg\"/>");

            var fs = new FileSystem();
            var container = new DirectoryContainer(new DirectoryInfoWrapper(fs, directory)).AsRoot();
            var options = new FromDirectoryOptions()
                .WithName("Sample")
                .WithPackage("sample")
                .WithVersion("1.0.0")
                .WithArchitecture(Architecture.X64)
                .WithModificationTime(DateTimeOffset.FromUnixTimeSeconds(1_700_000_000))
                .WithExecutableName("sample");
            configure?.Invoke(options);

            var result = await new ArchPackager().Pack(container, options);
            if (result.IsFailure)
                throw new InvalidOperationException($"Arch packaging failed: {result.Error}");
            await using var compressed = new MemoryStream();
            var write = await result.Value.WriteTo(compressed);
            if (write.IsFailure)
                throw new InvalidOperationException($"Writing the Arch package failed: {write.Error}");

            compressed.Position = 0;
            await using var zstd = new DecompressionStream(compressed);
            using var tar = new TarReader(zstd);
            var entries = new List<ArchiveEntry>();
            while (await tar.GetNextEntryAsync() is { } entry)
            {
                byte[] bytes = [];
                if (entry.EntryType == TarEntryType.RegularFile && entry.DataStream is not null)
                {
                    await using var data = new MemoryStream();
                    await entry.DataStream.CopyToAsync(data);
                    bytes = data.ToArray();
                }

                entries.Add(new ArchiveEntry(entry.Name.TrimEnd('/'), entry.EntryType, (int)entry.Mode, bytes));
            }

            return entries;
        }
        finally
        {
            directory.Delete(true);
        }
    }

    private sealed record ArchiveEntry(string Name, TarEntryType Type, int Mode, byte[] Bytes)
    {
        public string Text => Encoding.UTF8.GetString(Bytes);
    }
}
