using DotnetPackaging;

namespace DotnetPackaging.Deb.Tests;

public class DebControlDescriptionTests
{
    [Fact]
    public async Task Control_description_falls_back_to_the_application_name_when_none_is_supplied()
    {
        var fields = await PackAndReadControlFields(new FromDirectoryOptions().WithName("Sample App"));

        fields.Should().ContainKey("Description").WhoseValue.Should().Be("Sample App");
    }

    [Fact]
    public async Task Control_description_uses_the_supplied_description()
    {
        var fields = await PackAndReadControlFields(new FromDirectoryOptions()
            .WithName("Sample App")
            .WithDescription("Sample package for tests"));

        fields.Should().ContainKey("Description").WhoseValue.Should().Be("Sample package for tests");
    }

    private static async Task<IDictionary<string, string>> PackAndReadControlFields(FromDirectoryOptions options)
    {
        var controlTar = InMemoryDeb.Tar(await InMemoryDeb.Pack(options), "control.tar");
        var control = Encoding.UTF8.GetString(controlTar.Single(entry => entry.Name == "control").Data);

        return control
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split(": ", 2, StringSplitOptions.None))
            .Where(parts => parts.Length == 2)
            .ToDictionary(parts => parts[0], parts => parts[1], StringComparer.OrdinalIgnoreCase);
    }
}
