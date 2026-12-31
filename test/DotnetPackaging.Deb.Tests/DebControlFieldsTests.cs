using DotnetPackaging;

namespace DotnetPackaging.Deb.Tests;

public class DebControlFieldsTests
{
    [Fact]
    public async Task Control_includes_the_optional_fields_that_are_supplied()
    {
        var fields = await InMemoryDeb.ControlFields(new FromDirectoryOptions()
            .WithName("Sample App")
            .WithHomepage(new Uri("https://example.com/app"))
            .WithRecommends("libnotify-bin")
            .WithVcsGit("https://example.com/app.git")
            .WithVcsBrowser("https://example.com/app/src"));

        fields["Homepage"].Should().Be("https://example.com/app");
        fields["Recommends"].Should().Be("libnotify-bin");
        fields["Vcs-Git"].Should().Be("https://example.com/app.git");
        fields["Vcs-Browser"].Should().Be("https://example.com/app/src");
    }

    [Fact]
    public async Task Control_omits_the_optional_fields_that_are_not_supplied()
    {
        var fields = await InMemoryDeb.ControlFields(new FromDirectoryOptions().WithName("Sample App"));

        fields.Should().NotContainKeys("Homepage", "Recommends", "Vcs-Git", "Vcs-Browser");
    }

    [Fact]
    public async Task Installed_size_is_in_kibibytes()
    {
        var calculated = await InMemoryDeb.ControlFields(new FromDirectoryOptions().WithName("Sample App"));
        var supplied = await InMemoryDeb.ControlFields(new FromDirectoryOptions().WithName("Sample App").WithInstalledSize(5000));

        // 3 small files and the 6 directories that hold them
        calculated["Installed-Size"].Should().Be("9");
        supplied["Installed-Size"].Should().Be("5");
    }
}
