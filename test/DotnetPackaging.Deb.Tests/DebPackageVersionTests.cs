namespace DotnetPackaging.Deb.Tests;

public class DebPackageVersionTests
{
    [Theory]
    [InlineData("1.0.0", "1.0.0")]
    [InlineData("1.0.0-beta", "1.0.0~beta")]
    [InlineData("1.0.0-beta.2", "1.0.0~beta.2")]
    [InlineData("1.0.0-rc.1", "1.0.0~rc.1")]
    [InlineData("1.0.0-1", "1.0.0~1")]
    [InlineData("1.0.0-0.3.7", "1.0.0~0.3.7")]
    [InlineData("1.0.0-x-y.z", "1.0.0~x.y.z")]
    [InlineData("1.0.0+build.5", "1.0.0")]
    [InlineData("1.0.0-1+build.5", "1.0.0~1")]
    public async Task Control_version_uses_debian_prerelease_syntax(string semVer, string expected)
    {
        var fields = await InMemoryDeb.ControlFields(new FromDirectoryOptions().WithVersion(semVer));

        fields["Version"].Should().Be(expected);
    }
}
