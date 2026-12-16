using DotnetPackaging;

namespace DotnetPackaging.Rpm.Tests;

public class RpmDescriptionTests
{
    [Fact]
    public async Task Summary_and_description_fall_back_to_the_application_name_when_none_is_supplied()
    {
        var header = (await InMemoryRpm.Pack(new FromDirectoryOptions().WithName("Sample App"))).Header;

        header.GetStringArray(RpmTestTags.Summary).Should().ContainSingle().Which.Should().Be("Sample App");
        header.GetStringArray(RpmTestTags.Description).Should().ContainSingle().Which.Should().Be("Sample App");
    }
}
