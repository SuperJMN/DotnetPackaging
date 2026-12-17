using DotnetPackaging;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace DotnetPackaging.Deb.Tests;

public class DefaultPackageNameTests
{
    [Theory]
    [InlineData("Calculadora Científica", "calculadora-cientifica")]
    [InlineData("Música", "musica")]
    [InlineData("Año Nuevo", "ano-nuevo")]
    [InlineData("My - App", "my-app")]
    [InlineData("-My App-", "my-app")]
    [InlineData("Foo/Bar", "foo-bar")]
    [InlineData("FifoCalculator", "fifo-calculator")]
    [InlineData("FIFOCalculator", "fifo-calculator")]
    [InlineData("MyHTTPServer", "my-http-server")]
    [InlineData("Mp3Player", "mp3-player")]
    [InlineData("Win32Tool", "win32-tool")]
    [InlineData("Angor.Avalonia", "angor-avalonia")]
    [InlineData("DotnetDeployer.Fleet", "dotnet-deployer-fleet")]
    [InlineData("Notepad++", "notepad++")]
    [InlineData("dotnetdeployer-fleet", "dotnetdeployer-fleet")]
    [InlineData(".App", "app")]
    [InlineData("+-Foo", "foo")]
    [InlineData("-+Foo", "foo")]
    [InlineData("+App+", "app+")]
    [InlineData("CalculadoraCientífica", "calculadora-cientifica")]
    public async Task Default_package_name_is_derived_conventionally_from_application_name(string applicationName, string expectedPackage)
    {
        var packageName = await PackAndReadPackageName(new FromDirectoryOptions().WithName(applicationName));

        packageName.Should().Be(expectedPackage);
    }

    [Theory]
    [InlineData("Angor.Avalonia.Desktop", "angor-avalonia")]
    [InlineData("FifoCalculator", "fifo-calculator")]
    public async Task Default_package_name_is_derived_from_executable_when_application_name_is_absent(string executableName, string expectedPackage)
    {
        var packageName = await PackAndReadPackageName(new FromDirectoryOptions(), executableName: executableName);

        packageName.Should().Be(expectedPackage);
    }

    [Theory]
    [InlineData("計算機")]
    [InlineData("+++")]
    [InlineData("---")]
    public async Task Name_without_latin_letters_or_digits_falls_back_to_app_with_a_warning(string applicationName)
    {
        var sink = new CollectingSink();
        var logger = new LoggerConfiguration().WriteTo.Sink(sink).CreateLogger();

        var packageName = await PackAndReadPackageName(new FromDirectoryOptions().WithName(applicationName), logger: logger);

        packageName.Should().Be("app");
        sink.Events.Should().Contain(logEvent => logEvent.Level == LogEventLevel.Warning
                                                 && logEvent.RenderMessage().Contains("package name")
                                                 && logEvent.RenderMessage().Contains(applicationName)
                                                 && logEvent.RenderMessage().Contains("app")
                                                 && logEvent.RenderMessage().Contains("WithPackage"));
    }

    [Fact]
    public async Task Name_that_genuinely_derives_to_app_does_not_emit_fallback_warning()
    {
        var sink = new CollectingSink();
        var logger = new LoggerConfiguration().WriteTo.Sink(sink).CreateLogger();

        var packageName = await PackAndReadPackageName(new FromDirectoryOptions().WithName(".App"), logger: logger);

        packageName.Should().Be("app");
        sink.Events.Should().NotContain(logEvent => logEvent.Level == LogEventLevel.Warning
                                                    && logEvent.RenderMessage().Contains("package name"));
    }

    [Theory]
    [InlineData("angor.avalonia", "angor.avalonia")]
    [InlineData("FifoCalculator", "fifocalculator")]
    [InlineData("my_custom_pkg", "my-custom-pkg")]
    [InlineData("calculadora", "calculadora")]
    public async Task Explicit_package_option_keeps_existing_behavior(string explicitPackage, string expectedPackage)
    {
        var options = new FromDirectoryOptions()
            .WithName("Calculadora Científica")
            .WithPackage(explicitPackage);

        var packageName = await PackAndReadPackageName(options);

        packageName.Should().Be(expectedPackage);
    }

    [Fact]
    public async Task Derived_package_name_propagates_to_paths_and_default_desktop_entry_name()
    {
        var deb = await InMemoryDeb.Pack(new FromDirectoryOptions().WithName("Angor.Avalonia"));
        var data = InMemoryDeb.Tar(deb, "data.tar");
        var names = data.Select(entry => entry.Name).ToList();

        names.Should().Contain("opt/angor-avalonia/sample-app");
        names.Should().Contain("usr/bin/angor-avalonia");
        names.Should().Contain("usr/share/applications/com.angor-avalonia.desktop");
    }

    private static async Task<string> PackAndReadPackageName(
        FromDirectoryOptions options,
        string executableName = "sample-app",
        ILogger? logger = null)
    {
        var deb = await InMemoryDeb.Pack(options, executableName: executableName, logger: logger);
        var controlTar = InMemoryDeb.Tar(deb, "control.tar");
        var control = Encoding.UTF8.GetString(controlTar.Single(entry => entry.Name == "control").Data);

        return control
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split(": ", 2, StringSplitOptions.None))
            .Single(parts => parts.Length == 2 && string.Equals(parts[0], "Package", StringComparison.OrdinalIgnoreCase))[1];
    }

    private sealed class CollectingSink : ILogEventSink
    {
        public List<LogEvent> Events { get; } = new();

        public void Emit(LogEvent logEvent) => Events.Add(logEvent);
    }
}
