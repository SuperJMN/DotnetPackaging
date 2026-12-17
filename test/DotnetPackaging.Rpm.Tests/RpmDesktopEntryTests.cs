using DotnetPackaging;

namespace DotnetPackaging.Rpm.Tests;

public class RpmDesktopEntryTests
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

        var payload = RpmPackageFixture.ReadPayload(await InMemoryRpm.Pack(options, withIcon: true));

        payload.Single(entry => entry.Name == "usr/share/applications/io.github.example.calculadora.desktop").Data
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
        var payload = RpmPackageFixture.ReadPayload(await InMemoryRpm.Pack(new FromDirectoryOptions().WithName("Sample App")));

        Encoding.UTF8.GetString(payload.Single(entry => entry.Name == "usr/share/applications/com.sample-app.desktop").Data)
            .Should().Be(
                "[Desktop Entry]\n"
                + "Type=Application\n"
                + "Name=Sample App\n"
                + "Exec=\"/opt/sample-app/sample-app\"\n"
                + "Terminal=false\n"
                + "Categories=Utility;\n"
                + "StartupWMClass=sample-app\n");
    }
}
