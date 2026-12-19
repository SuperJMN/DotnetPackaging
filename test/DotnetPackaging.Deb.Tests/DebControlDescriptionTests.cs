using DotnetPackaging;

namespace DotnetPackaging.Deb.Tests;

public class DebControlDescriptionTests
{
    [Fact]
    public async Task Control_description_falls_back_to_the_application_name_when_none_is_supplied()
    {
        var fields = await InMemoryDeb.ControlFields(new FromDirectoryOptions().WithName("Sample App"));

        fields.Should().ContainKey("Description").WhoseValue.Should().Be("Sample App");
    }

    [Fact]
    public async Task Control_description_uses_the_supplied_description()
    {
        var fields = await InMemoryDeb.ControlFields(new FromDirectoryOptions()
            .WithName("Sample App")
            .WithDescription("Sample package for tests"));

        fields.Should().ContainKey("Description").WhoseValue.Should().Be("Sample package for tests");
    }
}
