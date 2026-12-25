using DotnetPackaging;

namespace DotnetPackaging.Deb.Tests;

public class DebDesktopEntryTests
{
    [Fact]
    public async Task Desktop_entry_is_utf8_and_has_no_appimage_keys()
    {
        var options = new FromDirectoryOptions()
            .WithName("Calculadora Científica")
            .WithPackage("calculadora")
            .WithId("io.github.example.calculadora")
            .WithVersion("1.2.3")
            .WithComment("Cálculo rápido")
            .WithCategories(new Categories(MainCategory.Office, AdditionalCategory.Finance))
            .WithKeywords(["cálculo", "math"])
            .WithVendor("Ñandú Labs");

        var data = InMemoryDeb.Tar(await InMemoryDeb.Pack(options, withIcon: true), "data.tar.gz");

        data.Single(entry => entry.Name == "usr/share/applications/io.github.example.calculadora.desktop").Data
            .Should().Equal(Encoding.UTF8.GetBytes(
                "[Desktop Entry]\n"
                + "Type=Application\n"
                + "Name=Calculadora Científica\n"
                + "Comment=Cálculo rápido\n"
                + "Icon=calculadora\n"
                + "Exec=\"/opt/calculadora/sample-app\"\n"
                + "Terminal=false\n"
                + "Categories=Office;Finance;\n"
                + "Keywords=cálculo;math;\n"
                + "StartupWMClass=sample-app\n"
                + "X-Developer-Name=Ñandú Labs\n"));
    }

    [Fact]
    public async Task Desktop_entry_without_categories_or_icon_declares_utility_and_no_icon()
    {
        var data = InMemoryDeb.Tar(await InMemoryDeb.Pack(new FromDirectoryOptions().WithName("Sample App")), "data.tar.gz");

        Encoding.UTF8.GetString(data.Single(entry => entry.Name == "usr/share/applications/com.sample-app.desktop").Data)
            .Should().Be(
                "[Desktop Entry]\n"
                + "Type=Application\n"
                + "Name=Sample App\n"
                + "Exec=\"/opt/sample-app/sample-app\"\n"
                + "Terminal=false\n"
                + "Categories=Utility;\n"
                + "StartupWMClass=sample-app\n");
    }

    [Fact]
    public async Task Desktop_entry_comment_falls_back_to_the_summary_with_its_line_breaks_escaped()
    {
        var options = new FromDirectoryOptions()
            .WithName("Sample App")
            .WithSummary("First line\nSecond line with a back\\slash")
            .WithDescription("Long description");

        var data = InMemoryDeb.Tar(await InMemoryDeb.Pack(options), "data.tar.gz");

        Encoding.UTF8.GetString(data.Single(entry => entry.Name == "usr/share/applications/com.sample-app.desktop").Data)
            .Split('\n').Should().Contain("Comment=First line\\nSecond line with a back\\\\slash");
    }

    [Fact]
    public async Task Desktop_entry_escapes_leading_spaces_and_special_characters_in_executable_path()
    {
        var options = new FromDirectoryOptions()
            .WithName(" Leading App")
            .WithPackage("sample-app");

        var data = InMemoryDeb.Tar(
            await InMemoryDeb.Pack(options, executableName: "my app\"$`%f"),
            "data.tar.gz");

        var lines = Encoding.UTF8.GetString(data.Single(entry => entry.Name == "usr/share/applications/com.sample-app.desktop").Data)
            .Split('\n');

        lines.Should().Contain("Name=\\sLeading App");
        lines.Should().Contain("Exec=\"/opt/sample-app/my app\\\\\"\\\\$\\\\`%%f\"");
    }
}
