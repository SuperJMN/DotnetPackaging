using DotnetPackaging;

namespace DotnetPackaging.Rpm.Tests;

public class RpmLauncherAndUnitTests
{
    [Fact]
    public async Task Launcher_preserves_non_ascii_executable_name_as_utf8_without_bom()
    {
        var options = new FromDirectoryOptions()
            .WithName("Sincronización")
            .WithPackage("sincronizacion")
            .WithVersion("1.0.0");

        var payload = RpmPackageFixture.ReadPayload(await InMemoryRpm.Pack(options, executableName: "sincronización"));

        payload.Single(entry => entry.Name == "usr/bin/sincronizacion").Data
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
            .WithService();

        var payload = RpmPackageFixture.ReadPayload(await InMemoryRpm.Pack(options, executableName: "sincronización"));

        payload.Single(entry => entry.Name == "usr/lib/systemd/system/sincronizacion.service").Data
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
