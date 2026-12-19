using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Xml.Linq;
using CSharpFunctionalExtensions;
using DotnetPackaging.AppImage.Core;
using FluentAssertions;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Zafiro.DivineBytes;
using Zafiro.DivineBytes.Unix;

namespace DotnetPackaging.AppImage.Tests;

public class AppImageEndToEndTests
{
    private const string FakeRuntime = "FAKE_RUNTIME";

    [Fact]
    public async Task Create_produces_appimage_bytes()
    {
        var root = Helpers.CreateApplicationRoot();
        var metadata = TestMetadata.Create("com.example.sample", "Sample App", "sample-app");
        var options = new AppImageOptions
        {
            IconNameOverride = Maybe<string>.From("custom-icon"),
        };

        var runtimeProvider = new FakeRuntimeProvider(FakeRuntime);
        var factory = new AppImageFactory(runtimeProvider);

        var result = await factory.Create(root, metadata, TestMetadata.Executable(root), Architecture.X64, options);

        result.Should().Succeed();
        var container = result.Value;

        container.Runtime.Architecture.Should().Be(Architecture.X64);
        (await ReadAllText(container.Runtime)).Should().Be(FakeRuntime);

        var paths = EnumeratePaths(container.Container).ToList();
        paths.Should().Contain(new[]
        {
            "AppRun",
            metadata.DesktopFileName,
            $"usr/bin/SampleApp",
            "usr/bin/config.json",
            $"usr/share/icons/hicolor/scalable/apps/{options.IconNameOverride.GetValueOrDefault()}.svg",
            $"usr/share/icons/hicolor/256x256/apps/{options.IconNameOverride.GetValueOrDefault()}.png",
            ".DirIcon",
        });

        var appImageBytesResult = await container.ToByteSource();
        appImageBytesResult.Should().Succeed();
        var appImageBytes = (await appImageBytesResult.Value.ReadAll()).Value;
        appImageBytes.Length.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task Pack_includes_the_icon_given_explicitly()
    {
        var root = Helpers.CreateApplicationRoot(withIcons: false);
        var icon = await CreateIcon(new Rgba32(255, 0, 0));
        var metadata = new AppImagePackagerMetadata();
        metadata.PackageOptions.WithIcon(icon);

        var files = await PackAndReadFiles(root, metadata);

        files["/usr/share/icons/hicolor/256x256/apps/sample-app.png"].Should().Equal((await icon.ReadAll()).Value);
        files["/.DirIcon"].Should().Equal((await icon.ReadAll()).Value);
    }

    [Fact]
    public async Task Pack_prefers_the_explicit_icon_over_discovered_ones()
    {
        var discoveredIcon = await CreateIcon(new Rgba32(0, 0, 255));
        var rootResult = new Dictionary<string, IByteSource>
        {
            ["SampleApp"] = ByteSource.FromBytes(Helpers.CreateElfBytes()),
            ["icon.svg"] = ByteSource.FromString("<svg>minimal-icon-content</svg>"),
            ["icon.png"] = discoveredIcon,
        }.ToRootContainer();
        rootResult.Should().Succeed();
        var icon = await CreateIcon(new Rgba32(255, 0, 0));
        var metadata = new AppImagePackagerMetadata();
        metadata.PackageOptions.WithIcon(icon);

        var files = await PackAndReadFiles(rootResult.Value, metadata);

        files["/usr/share/icons/hicolor/256x256/apps/sample-app.png"].Should().Equal((await icon.ReadAll()).Value);
        files["/.DirIcon"].Should().Equal((await icon.ReadAll()).Value);
        files.Keys.Should().NotContain("/usr/share/icons/hicolor/scalable/apps/sample-app.svg");
    }

    [Fact]
    public async Task Pack_places_the_discovered_icons_at_the_appdir_root_under_the_desktop_icon_name()
    {
        var root = Helpers.CreateApplicationRoot();

        var files = await PackAndReadFiles(root, new AppImagePackagerMetadata());

        Encoding.UTF8.GetString(files["/com.sample-app.desktop"]!).Should().Contain("Icon=sample-app\n");
        files["/sample-app.png"].Should().Equal(Helpers.CreateFilledBytes(64, 0x42));
        Encoding.UTF8.GetString(files["/sample-app.svg"]!).Should().Be("<svg>minimal-icon-content</svg>");
    }

    [Fact]
    public async Task Pack_places_the_explicit_icon_at_the_appdir_root()
    {
        var root = Helpers.CreateApplicationRoot(withIcons: false);
        var icon = await CreateIcon(new Rgba32(255, 0, 0));
        var metadata = new AppImagePackagerMetadata();
        metadata.PackageOptions.WithIcon(icon);

        var files = await PackAndReadFiles(root, metadata);

        files["/sample-app.png"].Should().Equal((await icon.ReadAll()).Value);
    }

    [Fact]
    public async Task Pack_warns_that_the_appimage_has_no_icon_when_none_can_be_found()
    {
        var root = Helpers.CreateApplicationRoot(withIcons: false);
        var sink = new CollectingSink();
        var logger = new LoggerConfiguration().WriteTo.Sink(sink).CreateLogger();

        var result = await new AppImagePackager(new FakeRuntimeProvider(FakeRuntime)).Pack(root, new AppImagePackagerMetadata(), logger);

        result.Should().Succeed();
        sink.Events.Should().Contain(logEvent => logEvent.Level == LogEventLevel.Warning
                                                 && logEvent.RenderMessage().Contains("icon")
                                                 && logEvent.RenderMessage().Contains("AppImage")
                                                 && logEvent.RenderMessage().Contains("sample-app"));
    }

    [Fact]
    public async Task Pack_without_descriptions_emits_no_placeholder_metadata()
    {
        var root = Helpers.CreateApplicationRoot();

        var files = await PackAndReadFiles(root, new AppImagePackagerMetadata());

        var desktopEntry = Encoding.UTF8.GetString(files["/com.sample-app.desktop"]!);
        var appStream = Encoding.UTF8.GetString(files["/usr/share/metainfo/com.sample-app.metainfo.xml"]!);
        desktopEntry.Should().NotContain("Comment=");
        appStream.Should().Contain("<summary>SampleApp</summary>");
        appStream.Should().NotContain("<description>");
    }

    [Fact]
    public async Task Pack_warns_that_the_appstream_metadata_lacks_a_description_when_none_is_supplied()
    {
        var root = Helpers.CreateApplicationRoot();
        var sink = new CollectingSink();
        var logger = new LoggerConfiguration().WriteTo.Sink(sink).CreateLogger();

        var result = await new AppImagePackager(new FakeRuntimeProvider(FakeRuntime)).Pack(root, new AppImagePackagerMetadata(), logger);

        result.Should().Succeed();
        sink.Events.Should().Contain(logEvent => logEvent.Level == LogEventLevel.Warning
                                                 && logEvent.RenderMessage().Contains("description"));
        sink.Events.Should().NotContain(logEvent => logEvent.RenderMessage().Contains("screenshot", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Pack_uses_the_supplied_description_in_desktop_and_appstream_metadata()
    {
        var root = Helpers.CreateApplicationRoot();
        var metadata = new AppImagePackagerMetadata();
        metadata.PackageOptions.WithDescription("Computes FIFO stock valuations");

        var files = await PackAndReadFiles(root, metadata);

        var desktopEntry = Encoding.UTF8.GetString(files["/com.sample-app.desktop"]!);
        var appStream = Encoding.UTF8.GetString(files["/usr/share/metainfo/com.sample-app.metainfo.xml"]!);
        desktopEntry.Should().Contain("Comment=Computes FIFO stock valuations\n");
        appStream.Should().Contain("<p>Computes FIFO stock valuations</p>");
    }

    [Fact]
    public async Task Pack_names_the_desktop_entry_and_appstream_files_after_the_application_id()
    {
        var root = Helpers.CreateApplicationRoot();
        var metadata = new AppImagePackagerMetadata();
        metadata.PackageOptions.WithId("io.github.example.sampleapp");

        var files = await PackAndReadFiles(root, metadata);

        files.Should().ContainKeys(
            "/io.github.example.sampleapp.desktop",
            "/usr/share/applications/io.github.example.sampleapp.desktop",
            "/usr/share/metainfo/io.github.example.sampleapp.metainfo.xml");
        files["/usr/share/applications/io.github.example.sampleapp.desktop"].Should().Equal(files["/io.github.example.sampleapp.desktop"]);
        var appStream = Encoding.UTF8.GetString(files["/usr/share/metainfo/io.github.example.sampleapp.metainfo.xml"]!);
        appStream.Should().Contain("<id>io.github.example.sampleapp</id>");
        appStream.Should().Contain("<launchable type=\"desktop-id\">io.github.example.sampleapp.desktop</launchable>");
    }

    [Fact]
    public async Task Pack_writes_the_supplied_options_to_the_appstream_metadata()
    {
        var metadata = new AppImagePackagerMetadata();
        metadata.PackageOptions.From(new Options
        {
            Id = "io.github.example.SampleApp",
            License = "Apache-2.0",
            Vendor = "Example Co.",
            ScreenshotUrls = new[]
            {
                new Uri("https://example.com/main%20window.png"),
                new Uri("https://example.com/settings.png"),
            },
        });

        var files = await PackAndReadFiles(Helpers.CreateApplicationRoot(), metadata);

        files.Should().ContainKey("/usr/share/applications/io.github.example.SampleApp.desktop");
        var component = XElement.Parse(Encoding.UTF8.GetString(files["/usr/share/metainfo/io.github.example.SampleApp.metainfo.xml"]!));
        component.Element("id")!.Value.Should().Be("io.github.example.SampleApp");
        component.Element("launchable")!.Value.Should().Be("io.github.example.SampleApp.desktop");
        component.Element("provides")!.Element("id")!.Value.Should().Be("io.github.example.SampleApp.desktop");
        component.Element("project_license")!.Value.Should().Be("Apache-2.0");
        component.Element("developer_name")!.Value.Should().Be("Example Co.");
        component.Element("screenshots")!.ToString(SaveOptions.DisableFormatting).Should().Be(
            "<screenshots>"
            + "<screenshot type=\"default\"><image>https://example.com/main%20window.png</image></screenshot>"
            + "<screenshot><image>https://example.com/settings.png</image></screenshot>"
            + "</screenshots>");
    }

    [Fact]
    public async Task Pack_warns_only_for_screenshots_without_an_absolute_https_url()
    {
        var sink = new CollectingSink();
        using var logger = new LoggerConfiguration().WriteTo.Sink(sink).CreateLogger();
        var metadata = new AppImagePackagerMetadata();
        metadata.PackageOptions.WithScreenshotUrls([
            new Uri("https://example.org/main.png"),
            new Uri("http://example.org/settings.png"),
            new Uri("relative.png", UriKind.Relative)
        ]);

        var result = await new AppImagePackager(new FakeRuntimeProvider(FakeRuntime)).Pack(Helpers.CreateApplicationRoot(), metadata, logger);

        result.Should().Succeed();
        var warnings = sink.Events.Where(e => e.Level == LogEventLevel.Warning).Select(e => e.RenderMessage());
        warnings.Should().Contain(message => message.Contains("http://example.org/settings.png") && message.Contains("HTTPS"));
        warnings.Should().Contain(message => message.Contains("relative.png") && message.Contains("HTTPS"));
        warnings.Should().NotContain(message => message.Contains("https://example.org/main.png"));
    }

    [Fact]
    public async Task Pack_omits_the_optional_appstream_elements_that_were_not_supplied()
    {
        var files = await PackAndReadFiles(Helpers.CreateApplicationRoot(), new AppImagePackagerMetadata());

        var component = XElement.Parse(Encoding.UTF8.GetString(files["/usr/share/metainfo/com.sample-app.metainfo.xml"]!));
        component.Elements().Select(element => element.Name.LocalName)
            .Should().Equal("id", "metadata_license", "name", "summary", "launchable", "provides");
    }

    [Fact]
    public async Task Pack_without_categories_declares_the_utility_category()
    {
        var root = Helpers.CreateApplicationRoot();

        var files = await PackAndReadFiles(root, new AppImagePackagerMetadata());

        Encoding.UTF8.GetString(files["/com.sample-app.desktop"]!).Should().Contain("Categories=Utility;\n");
    }

    [Fact]
    public async Task Pack_writes_the_desktop_entry_in_utf8_with_the_appimage_version()
    {
        var metadata = new AppImagePackagerMetadata();
        metadata.PackageOptions
            .WithName("Calculadora Científica")
            .WithPackage("calculadora")
            .WithId("io.github.example.calculadora")
            .WithVersion("1.2.3")
            .WithComment("Cálculo rápido")
            .WithCategories(new Categories(MainCategory.Office, AdditionalCategory.Finance))
            .WithKeywords(["cálculo", "math"])
            .WithVendor("Ñandú Labs");

        var files = await PackAndReadFiles(Helpers.CreateApplicationRoot(), metadata);

        files["/io.github.example.calculadora.desktop"].Should().Equal(Encoding.UTF8.GetBytes(
            "[Desktop Entry]\n"
            + "Type=Application\n"
            + "Name=Calculadora Científica\n"
            + "Comment=Cálculo rápido\n"
            + "Icon=calculadora\n"
            + "Exec=\"/usr/bin/SampleApp\"\n"
            + "Terminal=false\n"
            + "Categories=Office;Finance;\n"
            + "Keywords=cálculo;math;\n"
            + "StartupWMClass=SampleApp\n"
            + "X-Developer-Name=Ñandú Labs\n"
            + "X-AppImage-Version=1.2.3\n"));
    }

    [Fact]
    public async Task Pack_warns_when_the_application_id_is_not_reverse_dns()
    {
        var root = Helpers.CreateApplicationRoot();
        var sink = new CollectingSink();
        var logger = new LoggerConfiguration().WriteTo.Sink(sink).CreateLogger();

        var result = await new AppImagePackager(new FakeRuntimeProvider(FakeRuntime)).Pack(root, new AppImagePackagerMetadata(), logger);

        result.Should().Succeed();
        sink.Events.Should().Contain(logEvent => logEvent.Level == LogEventLevel.Warning
                                                 && logEvent.RenderMessage().Contains("reverse-DNS")
                                                 && logEvent.RenderMessage().Contains("com.sample-app"));
    }

    [Fact]
    public async Task Pack_does_not_warn_about_a_reverse_dns_application_id()
    {
        var root = Helpers.CreateApplicationRoot();
        var sink = new CollectingSink();
        var logger = new LoggerConfiguration().WriteTo.Sink(sink).CreateLogger();
        var metadata = new AppImagePackagerMetadata();
        metadata.PackageOptions.WithId("io.github.example.sampleapp");

        var result = await new AppImagePackager(new FakeRuntimeProvider(FakeRuntime)).Pack(root, metadata, logger);

        result.Should().Succeed();
        sink.Events.Should().NotContain(logEvent => logEvent.RenderMessage().Contains("reverse-DNS"));
    }

    private static async Task<Dictionary<string, byte[]?>> PackAndReadFiles(IContainer root, AppImagePackagerMetadata metadata)
    {
        var packager = new AppImagePackager(new FakeRuntimeProvider(FakeRuntime));

        var result = await packager.Pack(root, metadata);

        result.Should().Succeed();
        var squashFs = (await result.Value.ReadAll()).Value.Skip(FakeRuntime.Length).ToArray();
        return SquashFSTests.SquashFsReader.Walk(squashFs).ToDictionary(entry => entry.Path, entry => entry.Content);
    }

    private static async Task<IIcon> CreateIcon(Rgba32 color)
    {
        using var image = new Image<Rgba32>(64, 64, color);
        var icon = await Icon.FromImage(image);
        icon.Should().Succeed();
        return icon.Value;
    }

    private static IEnumerable<string> EnumeratePaths(UnixDirectory directory, string prefix = "")
    {
        foreach (var file in directory.Files)
        {
            var filePath = string.IsNullOrEmpty(prefix) ? file.Name : $"{prefix}/{file.Name}";
            yield return filePath;
        }

        foreach (var subDir in directory.Subdirectories)
        {
            var nextPrefix = string.IsNullOrEmpty(prefix) ? subDir.Name : $"{prefix}/{subDir.Name}";
            foreach (var path in EnumeratePaths(subDir, nextPrefix))
            {
                yield return path;
            }
        }
    }

    private static async Task<string> ReadAllText(IByteSource source)
    {
        return (await source.ReadAllText(Encoding.UTF8)).Value;
    }

    private sealed class CollectingSink : ILogEventSink
    {
        public List<LogEvent> Events { get; } = new();

        public void Emit(LogEvent logEvent) => Events.Add(logEvent);
    }

    private static class Helpers
    {
        public static RootContainer CreateApplicationRoot(bool withIcons = true)
        {
            var files = new Dictionary<string, IByteSource>
            {
                ["SampleApp"] = ByteSource.FromBytes(CreateElfBytes()),
                ["config.json"] = ByteSource.FromString("{\"key\":\"value-with-length\"}"),
            };

            if (withIcons)
            {
                files["icon.svg"] = ByteSource.FromString("<svg>minimal-icon-content</svg>");
                files["icon.png"] = ByteSource.FromBytes(CreateFilledBytes(64, 0x42));
            }

            var rootResult = files.ToRootContainer();
            rootResult.Should().Succeed();
            return rootResult.Value;
        }

        public static byte[] CreateElfBytes()
        {
            var bytes = new byte[32];
            bytes[0] = 0x7F;
            bytes[1] = (byte)'E';
            bytes[2] = (byte)'L';
            bytes[3] = (byte)'F';

            bytes[4] = 2; // 64-bit
            bytes[5] = 1; // little endian

            var executableType = BitConverter.GetBytes((short)2);
            Array.Copy(executableType, 0, bytes, 16, executableType.Length);

            var machine = BitConverter.GetBytes((short)0x3E);
            Array.Copy(machine, 0, bytes, 18, machine.Length);

            return bytes;
        }

        public static byte[] CreateFilledBytes(int length, byte value)
        {
            var bytes = new byte[length];
            Array.Fill(bytes, value);
            return bytes;
        }
    }
}
