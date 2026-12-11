using System.Formats.Tar;
using DotnetPackaging;
using DotnetPackaging.Arch;
using CSharpFunctionalExtensions;
using FluentAssertions;
using SharpCompress.Compressors.ZStandard;
using System.IO.Abstractions;
using Xunit;
using Zafiro.DivineBytes;
using Zafiro.DivineBytes.System.IO;
using IOPath = System.IO.Path;

namespace DotnetPackaging.Arch.Tests;

public class ArchLayoutTests
{
    [Fact]
    public async Task Package_contains_pkginfo_launcher_desktop_and_publish_tree()
    {
        var dir = Directory.CreateTempSubdirectory();
        await File.WriteAllTextAsync(IOPath.Combine(dir.FullName, "Phoenixml.Editor"), "#!/bin/sh\n");
        var fs = new FileSystem();
        var root = new DirectoryContainer(new DirectoryInfoWrapper(fs, dir)).AsRoot();
        var metadata = new PackageMetadata("Phoenixml Editor", Architecture.X64, false, "phoenixml-editor", "0.21.0")
        {
            Name = "Phoenixml Editor",
            Architecture = Architecture.X64,
            Package = "phoenixml-editor",
            Version = "0.21.0",
            ModificationTime = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000),
            License = "Apache-2.0",
            Summary = "XML editor",
        };
        var executable = root.ResourcesWithPathsRecursive().Single();
        var layout = ArchLayoutBuilder.Build(root, metadata, executable);

        layout.Entries.Should().Contain(e => e.Path == ".PKGINFO");
        layout.Entries.Should().Contain(e => e.Path == "opt/phoenixml-editor/Phoenixml.Editor");
        layout.Entries.Should().Contain(e => e.Path == "usr/bin/phoenixml-editor" && e.Mode == 0b111_101_101);
        layout.Entries.Should().Contain(e => e.Path == "usr/share/applications/phoenixml-editor.desktop");
        var pkgInfoFile = await layout.Entries.Single(e => e.Path == ".PKGINFO").Content.ToTempFile();
        pkgInfoFile.IsSuccess.Should().BeTrue();
        using var pkgInfoLease = pkgInfoFile.Value;
        var pkgInfo = await File.ReadAllTextAsync(pkgInfoLease.Path);
        pkgInfo.Should().Contain("pkgname = phoenixml-editor");
        pkgInfo.Should().Contain("pkgver = 0.21.0-1");
        pkgInfo.Should().Contain("arch = x86_64");
        dir.Delete(true);
    }

    [Fact]
    public async Task Archive_is_zstd_compressed_gnu_tar()
    {
        var package = await BuildFixture();
        await using var compressed = package.OpenRead();
        await using var zstd = new DecompressionStream(compressed);
        using var tar = new TarReader(zstd, leaveOpen: false);
        var entries = new List<string>();
        while (await tar.GetNextEntryAsync() is { } entry)
            entries.Add(entry.Name);
        entries.Should().Contain(".PKGINFO");
        entries.Should().Contain("usr/bin/sample");
    }

    [Fact]
    public async Task Service_package_contains_systemd_unit_and_install_hook()
    {
        var dir = Directory.CreateTempSubdirectory();
        await File.WriteAllTextAsync(IOPath.Combine(dir.FullName, "worker"), "#!/bin/sh\n");
        var fs = new FileSystem();
        var root = new DirectoryContainer(new DirectoryInfoWrapper(fs, dir)).AsRoot();
        var metadata = new PackageMetadata("Worker", Architecture.X64, true, "worker", "1.0.0")
        {
            Name = "Worker",
            Architecture = Architecture.X64,
            Package = "worker",
            Version = "1.0.0",
            ModificationTime = DateTimeOffset.UtcNow,
            Service = Maybe<ServiceDefinition>.From(new ServiceDefinition()),
        };
        var executable = root.ResourcesWithPathsRecursive().Single();
        var layout = ArchLayoutBuilder.Build(root, metadata, executable);

        layout.Entries.Should().Contain(e => e.Path == ".INSTALL");
        layout.Entries.Should().Contain(e => e.Path == "usr/lib/systemd/system/worker.service");
        var package = await ArchArchiveWriter.Build(metadata, layout).ToTempFile(".pkg.tar.zst");
        package.IsSuccess.Should().BeTrue();
        using var file = package.Value;
        dir.Delete(true);
    }

    private static async Task<MaterializedByteSourceFile> BuildFixture()
    {
        var dir = Directory.CreateTempSubdirectory();
        await File.WriteAllTextAsync(IOPath.Combine(dir.FullName, "sample"), "#!/bin/sh\n");
        var fs = new FileSystem();
        var root = new DirectoryContainer(new DirectoryInfoWrapper(fs, dir)).AsRoot();
        var metadata = new PackageMetadata("Sample", Architecture.X64, false, "sample", "1.0.0")
        {
            Name = "Sample",
            Architecture = Architecture.X64,
            Package = "sample",
            Version = "1.0.0",
            ModificationTime = DateTimeOffset.UtcNow,
        };
        var executable = root.ResourcesWithPathsRecursive().Single();
        var layout = ArchLayoutBuilder.Build(root, metadata, executable);
        var source = ArchArchiveWriter.Build(metadata, layout);
        var file = await source.ToTempFile(".pkg.tar.zst");
        if (file.IsFailure) throw new InvalidOperationException(file.Error);
        dir.Delete(true);
        return file.Value;
    }
}
