using DotnetPackaging;

namespace DotnetPackaging.Deb.Tests;

public class DebLauncherAndUnitTests
{
    [Fact]
    public async Task Launcher_preserves_non_ascii_executable_name_as_utf8_without_bom()
    {
        var options = new FromDirectoryOptions()
            .WithName("Sincronización")
            .WithPackage("sincronizacion")
            .WithVersion("1.0.0")
            .WithExecutableName("sincronización");

        var data = InMemoryDeb.Tar(await InMemoryDeb.Pack(options, executableName: "sincronización"), "data.tar.gz");

        data.Single(entry => entry.Name == "usr/bin/sincronizacion").Data
            .Should().Equal(Encoding.UTF8.GetBytes(
                "#!/usr/bin/env sh\n"
                + "\"/opt/sincronizacion/sincronización\" \"$@\""));
    }

    [Fact]
    public async Task Systemd_unit_preserves_non_ascii_description_and_executable_name_as_utf8_without_bom()
    {
        var options = new FromDirectoryOptions()
            .WithName("Sincronización")
            .WithPackage("sincronizacion")
            .WithVersion("1.0.0")
            .WithDescription("Servicio de sincronización")
            .WithExecutableName("sincronización")
            .WithService();

        var data = InMemoryDeb.Tar(await InMemoryDeb.Pack(options, executableName: "sincronización"), "data.tar.gz");

        data.Single(entry => entry.Name == "lib/systemd/system/sincronizacion.service").Data
            .Should().Equal(Encoding.UTF8.GetBytes(
                "[Unit]\n"
                + "Description=Servicio de sincronización\n"
                + "After=network.target\n"
                + "\n"
                + "[Service]\n"
                + "Type=simple\n"
                + "ExecStart=/opt/sincronizacion/sincronización\n"
                + "WorkingDirectory=/opt/sincronizacion\n"
                + "Restart=on-failure\n"
                + "RestartSec=10\n"
                + "SyslogIdentifier=sincronizacion\n"
                + "\n"
                + "[Install]\n"
                + "WantedBy=multi-user.target\n"));
    }
}
