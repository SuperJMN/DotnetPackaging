namespace DotnetPackaging.Rpm.Tests;

public class RpmPackageVersionTests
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
    public async Task Header_and_lead_use_the_same_rpm_version(string semVer, string expected)
    {
        var rpm = await InMemoryRpm.Pack(new FromDirectoryOptions().WithPackage("sample").WithVersion(semVer));

        rpm.Header.GetString(RpmTestTags.Version).Should().Be(expected);
        rpm.LeadName.Should().Be($"sample-{expected}-1");
    }
}
