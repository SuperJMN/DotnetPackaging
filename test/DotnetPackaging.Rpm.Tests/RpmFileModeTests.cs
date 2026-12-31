using DotnetPackaging;

namespace DotnetPackaging.Rpm.Tests;

public class RpmFileModeTests
{
    [Fact]
    public async Task Only_programs_can_be_executed()
    {
        var package = await InMemoryRpm.Pack(
            new FromDirectoryOptions().WithName("Sample App"),
            scripts: [("tools/helper.sh", "#!/bin/sh\n"), ("notes.txt", "Just some text")]);

        var names = package.Header.GetStringArray(RpmTestTags.BaseNames);
        var modes = package.Header.GetInt16Array(RpmTestTags.FileModes);
        string PermissionsOf(string name) => Convert.ToString(modes[Array.IndexOf(names.ToArray(), name)] & 0x1FF, 8);

        PermissionsOf("helper.sh").Should().Be("755");
        PermissionsOf("notes.txt").Should().Be("644");
    }
}
