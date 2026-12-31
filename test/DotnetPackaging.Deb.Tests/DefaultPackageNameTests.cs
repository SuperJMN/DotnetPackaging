using DotnetPackaging;
using DotnetPackaging.Tool.Commands;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace DotnetPackaging.Deb.Tests;

public class DefaultPackageNameTests
{
    [Theory]
    [InlineData("deb")]
    [InlineData("rpm")]
    [InlineData("arch")]
    [InlineData("appimage")]
    public void Linux_commands_accept_a_package_name_from_directory_and_project(string format)
    {
        var root = new RootCommand
        {
            DebCommand.GetCommand(), RpmCommand.GetCommand(), ArchCommand.GetCommand(), AppImageCommand.GetCommand()
        };

        root.Parse([format, "from-directory", "--directory", "publish", "--output", "out", "--package", "LegacyApp.Tools"])
            .Errors.Should().BeEmpty();
        root.Parse([format, "from-project", "--project", "App.csproj", "--output", "out", "--package", "LegacyApp.Tools"])
            .Errors.Should().BeEmpty();
    }

    [Fact]
    public async Task Cli_package_override_keeps_the_display_name_and_uses_explicit_name_sanitization()
    {
        var options = BindLinuxMetadata("--application-name", "計算機", "--package", "LegacyApp.Tools");

        options.Package.Value.Should().Be("LegacyApp.Tools");
        var data = InMemoryDeb.Tar(await InMemoryDeb.Pack(options), "data.tar.gz");
        var desktop = data.Single(entry => entry.Name == "usr/share/applications/com.legacyapp.tools.desktop");
        Encoding.UTF8.GetString(desktop.Data).Split('\n').Should().Contain("Name=計算機");
    }

    [Fact]
    public async Task Omitting_the_cli_package_option_leaves_the_name_to_be_derived()
    {
        var options = BindLinuxMetadata("--application-name", "LegacyApp.Tools");

        options.Package.HasNoValue.Should().BeTrue();
        (await PackAndReadPackageName(options)).Should().Be("legacy-app-tools");
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("../")]
    public void Package_names_without_any_letters_or_digits_are_rejected_during_parsing(string package)
    {
        var command = DebCommand.GetCommand();

        command.Parse(["from-directory", "--directory", "publish", "--output", "out", "--package", package])
            .Errors.Should().NotBeEmpty();
    }

    [Theory]
    [InlineData(".foo", ".foo")]
    [InlineData("+foo", "+foo")]
    [InlineData("_Foo", "-foo")]
    [InlineData("計.foo", ".foo")]
    public async Task Debian_rejects_normalized_package_names_starting_with_punctuation(string input, string normalized)
    {
        var options = BindLinuxMetadata("--package", input);

        var result = await new DebPackager().Pack(InMemoryDeb.CreateRoot(), options);

        result.IsFailure.Should().BeTrue();
        result.Error.Should().Contain(normalized).And.Contain("must start");
    }

    private static FromDirectoryOptions BindLinuxMetadata(params string[] args)
    {
        var metadata = new MetadataOptionSet(includePackage: true);
        var command = new RootCommand();
        metadata.AddTo(command);
        var parseResult = command.Parse(args);
        parseResult.Errors.Should().BeEmpty();
        var options = new FromDirectoryOptions();
        options.From(metadata.CreateBinder().Bind(parseResult));
        return options;
    }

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
                                                 && logEvent.RenderMessage().Contains("--package")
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
    [InlineData("計1.Foo", "1.foo")]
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
        var data = InMemoryDeb.Tar(deb, "data.tar.gz");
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
        var controlTar = InMemoryDeb.Tar(deb, "control.tar.gz");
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
