using FluentAssertions;

namespace DotnetPackaging.AppImage.Tests;

public class LineEndingTests
{
    [Theory]
    [MemberData(nameof(MaintainerScripts))]
    public void Deb_maintainer_scripts_use_line_feeds_only(string script)
    {
        script.Should().StartWith("#!/bin/sh\n");
        script.Should().NotContain("\r");
    }

    public static TheoryData<string> MaintainerScripts() => new()
    {
        TextTemplates.PostInstScript("app"),
        TextTemplates.PreRmScript("app"),
        TextTemplates.PostRmScript("app")
    };
}
