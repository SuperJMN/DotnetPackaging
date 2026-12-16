using System.Xml.Linq;
using DotnetPackaging;

namespace DotnetPackaging.Rpm.Tests;

public class RpmAppStreamTests
{
    [Fact]
    public async Task Appstream_metadata_contains_the_supplied_options()
    {
        var options = new FromDirectoryOptions();
        options.From(new Options
        {
            Name = "Sample App",
            Id = "io.github.example.Sample",
            License = "Apache-2.0",
            Vendor = "Example Co.",
            ScreenshotUrls = new[]
            {
                new Uri("https://example.com/main%20window.png"),
                new Uri("https://example.com/settings.png"),
            },
        });

        var payload = RpmPackageFixture.ReadPayload(await InMemoryRpm.Pack(options));

        payload.Should().Contain(entry => entry.Name == "usr/share/applications/io.github.example.Sample.desktop");
        var component = ReadComponent(payload, "usr/share/metainfo/io.github.example.Sample.metainfo.xml");
        component.Element("id")!.Value.Should().Be("io.github.example.Sample");
        component.Element("launchable")!.Value.Should().Be("io.github.example.Sample.desktop");
        component.Element("provides")!.Element("id")!.Value.Should().Be("io.github.example.Sample.desktop");
        component.Element("project_license")!.Value.Should().Be("Apache-2.0");
        component.Element("developer_name")!.Value.Should().Be("Example Co.");
        component.Element("screenshots")!.ToString(SaveOptions.DisableFormatting).Should().Be(
            "<screenshots>"
            + "<screenshot type=\"default\"><image>https://example.com/main%20window.png</image></screenshot>"
            + "<screenshot><image>https://example.com/settings.png</image></screenshot>"
            + "</screenshots>");
    }

    [Fact]
    public async Task Appstream_metadata_omits_the_optional_elements_that_were_not_supplied()
    {
        var payload = RpmPackageFixture.ReadPayload(await InMemoryRpm.Pack(new FromDirectoryOptions().WithName("Sample App")));

        var component = ReadComponent(payload, "usr/share/metainfo/com.sample-app.metainfo.xml");
        component.Elements().Select(element => element.Name.LocalName)
            .Should().Equal("id", "metadata_license", "name", "summary", "launchable", "provides");
    }

    private static XElement ReadComponent(IReadOnlyList<CpioEntry> payload, string path)
    {
        return XElement.Parse(Encoding.UTF8.GetString(payload.Single(entry => entry.Name == path).Data));
    }
}
