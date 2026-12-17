using CSharpFunctionalExtensions;
using FluentAssertions;

namespace DotnetPackaging.AppImage.Tests;

public class UpdateInformationTests
{
    [Theory]
    [InlineData("zsync|https://example.com/downloads/Sample-x86_64.AppImage.zsync")]
    [InlineData("gh-releases-zsync|SuperJMN|Sample|latest|Sample-*-x86_64.AppImage.zsync")]
    [InlineData("pling-v1-zsync|1623134|*-stable-x86_64.AppImage")]
    public void Parse_accepts_the_transports_appimagetool_accepts(string raw)
    {
        var result = UpdateInformation.Parse(raw);

        result.Should().Succeed().Which.ToString().Should().Be(raw);
    }

    [Theory]
    [InlineData("")]
    [InlineData("https://example.com/Sample.AppImage.zsync")]
    [InlineData("bintray-zsync|owner|repo|package|Sample-_latestVersion-x86_64.AppImage.zsync")]
    [InlineData("zsync|")]
    [InlineData("zsync|https://example.com/a.zsync|extra")]
    [InlineData("gh-releases-zsync|SuperJMN|Sample|latest")]
    [InlineData("gh-releases-zsync|SuperJMN||latest|Sample-*-x86_64.AppImage.zsync")]
    [InlineData("pling-v1-zsync|1623134")]
    [InlineData("zsync|https://example.com/Sample.AppImage.zsync\n")]
    [InlineData("gh-releases-zsync|Super\tJMN|Sample|latest|Sample-*-x86_64.AppImage.zsync")]
    public void Parse_rejects_malformed_update_information(string raw)
    {
        UpdateInformation.Parse(raw).Should().Fail();
    }

    [Fact]
    public void GitHubReleases_builds_the_gh_releases_zsync_string()
    {
        var result = UpdateInformation.GitHubReleases("SuperJMN", "Sample", "latest", "Sample-*-x86_64.AppImage.zsync");

        result.Should().Succeed().Which.ToString().Should().Be("gh-releases-zsync|SuperJMN|Sample|latest|Sample-*-x86_64.AppImage.zsync");
    }

    [Theory]
    [InlineData("Super|JMN", "Sample", "latest", "Sample-*.zsync")]
    [InlineData("SuperJMN", "", "latest", "Sample-*.zsync")]
    [InlineData("SuperJMN", "Sample", "lat\nest", "Sample-*.zsync")]
    [InlineData("SuperJMN", "Sample", "latest", "Sample-*.zsync|other")]
    public void GitHubReleases_rejects_fields_that_would_break_the_string(string owner, string repo, string release, string pattern)
    {
        UpdateInformation.GitHubReleases(owner, repo, release, pattern).Should().Fail();
    }

    [Fact]
    public void Zsync_builds_the_zsync_string_from_an_absolute_url()
    {
        var result = UpdateInformation.Zsync(new Uri("https://example.com/downloads/Sample-x86_64.AppImage.zsync"));

        result.Should().Succeed().Which.ToString().Should().Be("zsync|https://example.com/downloads/Sample-x86_64.AppImage.zsync");
    }

    [Theory]
    [InlineData("downloads/Sample-x86_64.AppImage.zsync")]
    [InlineData("ftp://example.com/Sample-x86_64.AppImage.zsync")]
    public void Zsync_rejects_urls_that_update_tools_cannot_download(string url)
    {
        UpdateInformation.Zsync(new Uri(url, UriKind.RelativeOrAbsolute)).Should().Fail();
    }

    [Fact]
    public void Update_information_with_the_same_string_is_equal()
    {
        var parsed = UpdateInformation.Parse("gh-releases-zsync|SuperJMN|Sample|latest|Sample-*-x86_64.AppImage.zsync").Value;
        var built = UpdateInformation.GitHubReleases("SuperJMN", "Sample", "latest", "Sample-*-x86_64.AppImage.zsync").Value;

        parsed.Should().Be(built);
    }
}
