using CSharpFunctionalExtensions;
using DotnetPackaging.AppImage.Metadata;
using FluentAssertions;
using Zafiro.DivineBytes;
using Zafiro.DivineBytes.Unix;

namespace DotnetPackaging.AppImage.Tests;

public class AppDirPermissionsTests
{
    [Fact]
    public async Task Only_programs_can_be_executed()
    {
        var files = new Dictionary<string, IByteSource>
        {
            ["AppRun"] = ByteSource.FromString("launcher"),
            ["usr/bin/app"] = ByteSource.FromString("main"),
            ["usr/bin/tools/run.sh"] = ByteSource.FromString("#!/bin/sh\n"),
            // Same name as the main program, but not a program
            ["usr/share/app"] = ByteSource.FromString("data"),
        };

        var root = (await AppDirPermissions.Apply(files.ToRootContainer().Value, "/usr/bin/app")).Value;
        var usr = root.Subdirectories.Single();
        var bin = usr.Subdirectories.Single(directory => directory.Name == "bin");
        var share = usr.Subdirectories.Single(directory => directory.Name == "share");

        root.Files.Single().Permissions.OtherExec.Should().BeTrue();
        bin.Files.Single().Permissions.OtherExec.Should().BeTrue();
        bin.Subdirectories.Single().Files.Single().Permissions.OtherExec.Should().BeTrue();
        share.Files.Single().Permissions.OtherExec.Should().BeFalse();
    }
}
