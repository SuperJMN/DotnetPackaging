using CSharpFunctionalExtensions;
using DotnetPackaging;
using Zafiro.DivineBytes;

namespace DotnetPackaging.Deb.Tests;

public class ExecutableFilesTests
{
    [Fact]
    public async Task Finds_elf_programs_and_scripts_but_not_shared_libraries()
    {
        var files = new Dictionary<string, IByteSource>
        {
            ["app"] = ByteSource.FromString("main"),
            ["tools/helper"] = Elf(type: 3),
            ["tools/run.sh"] = ByteSource.FromString("#!/bin/sh"),
            ["libnative.so"] = Elf(type: 3),
            ["libnative.so.1.2"] = Elf(type: 3),
            ["object.o"] = Elf(type: 1),
            ["app.dll"] = ByteSource.FromString("MZ, followed by more text"),
            ["empty"] = ByteSource.FromBytes([]),
        };

        var executables = await ExecutableFiles.Find(files.ToRootContainer().Value, "app");

        executables.IsSuccess.Should().BeTrue();
        executables.Value.Should().BeEquivalentTo("app", "tools/helper", "tools/run.sh");
    }

    [Fact]
    public async Task Deb_gives_execution_permission_to_every_program()
    {
        var files = new Dictionary<string, IByteSource>
        {
            ["app"] = Elf(type: 2),
            ["tools/helper"] = Elf(type: 3),
            ["app.dll"] = ByteSource.FromString("MZ, followed by more text"),
        };

        var deb = await new DebPackager()
            .Pack(files.ToRootContainer().Value, new FromDirectoryOptions().WithName("Sample App").WithExecutableName("app"))
            .Bind(source => source.ReadAll());
        var data = InMemoryDeb.Tar(ArArchiveReader.Read(deb.Value), "data.tar.gz");

        PermissionsOf("app").Should().Be("755");
        PermissionsOf("helper").Should().Be("755");
        PermissionsOf("app.dll").Should().Be("644");

        string PermissionsOf(string name) =>
            Convert.ToString((int)data.Single(entry => entry.Name.StartsWith("opt/") && entry.Name.EndsWith("/" + name)).Mode, 8);
    }

    private static IByteSource Elf(byte type)
    {
        var bytes = new byte[64];
        "\u007fELF"u8.CopyTo(bytes);
        bytes[4] = 2;
        bytes[5] = 1;
        bytes[16] = type;
        bytes[18] = 0x3E;
        return ByteSource.FromBytes(bytes);
    }
}
