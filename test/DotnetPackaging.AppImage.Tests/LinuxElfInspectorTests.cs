using FluentAssertions;
using Zafiro.DivineBytes;

namespace DotnetPackaging.AppImage.Tests;

public class LinuxElfInspectorTests
{
    [Fact]
    public async Task Detects_x86_in_an_elf32_executable()
    {
        var executable = SyntheticElf.Create(32).Bytes;

        var architecture = await ByteSource.FromBytes(executable).GetArchitecture();

        architecture.Should().Succeed();
        architecture.Value.Should().Be(Architecture.X86);
    }

    [Fact]
    public async Task Detects_arm_in_a_position_independent_elf32_executable()
    {
        var executable = SyntheticElf.Create(32).Bytes;
        executable[16] = 3; // ET_DYN
        executable[18] = 0x28; // EM_ARM

        var architecture = await ByteSource.FromBytes(executable).GetArchitecture();

        architecture.Should().Succeed();
        architecture.Value.Should().Be(Architecture.Arm32);
    }
}
