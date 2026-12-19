using System.Diagnostics;
using System.Formats.Tar;
using SharpCompress.Compressors.ZStandard;
using System.Security.Cryptography;
using System.CommandLine.Parsing;
using DotnetPackaging.Tool.Commands;
using FluentAssertions;
using Xunit;
using Xunit.Sdk;
using System.Runtime.InteropServices;
using System.Xml.Linq;

namespace DotnetPackaging.E2E.Tests;

public class PackagingTests : IDisposable
{
    private readonly TempDirectory temp;
    private readonly string repoRoot;
    private readonly string projectPath;

    public PackagingTests()
    {
        temp = new TempDirectory();
        repoRoot = GetRepositoryRoot();
        projectPath = Path.Combine(repoRoot, "test", "test-input", "TestApp", "TestApp.csproj");
    }

    [Theory]
    [InlineData("appimage")]
    [InlineData("arch")]
    [InlineData("deb")]
    [InlineData("dmg")]
    [InlineData("exe")]
    [InlineData("msix")]
    [InlineData("rpm")]
    public void From_project_accepts_the_framework_option(string format)
    {
        var root = new System.CommandLine.RootCommand
        {
            AppImageCommand.GetCommand(), ArchCommand.GetCommand(), DebCommand.GetCommand(),
            DmgCommand.GetCommand(), ExeCommand.GetCommand(), MsixCommand.GetCommand(), RpmCommand.GetCommand()
        };

        var result = root.Parse([format, "from-project", "--project", projectPath, "--output", "package", "--framework", "net10.0"]);

        result.Errors.Should().BeEmpty();
    }

    [Fact]
    public async Task From_project_packages_the_selected_framework_and_its_conditional_metadata()
    {
        var project = Path.Combine(temp.Path, "Sample.csproj");
        await File.WriteAllTextAsync(project, """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <OutputType>Exe</OutputType>
                <TargetFrameworks>net10.0-windows;net10.0</TargetFrameworks>
                <AssemblyName>DefaultApp</AssemblyName>
                <Version>1.0.0</Version>
              </PropertyGroup>
              <PropertyGroup Condition="'$(TargetFramework)' == 'net10.0'">
                <AssemblyName>SelectedApp</AssemblyName>
                <Version>2.3.4</Version>
              </PropertyGroup>
            </Project>
            """);
        await File.WriteAllTextAsync(Path.Combine(temp.Path, "Program.cs"), "System.Console.WriteLine(42);");

        var extracted = await PackAndExtractArchProject(project, "-f", "net10.0");

        extracted.GetFiles("SelectedApp", SearchOption.AllDirectories).Should().NotBeEmpty();
        File.ReadAllText(Path.Combine(extracted.FullName, ".PKGINFO")).Should().Contain("pkgver = 2.3.4-1");
    }

    [Fact]
    public async Task Can_create_AppImage()
    {
        var output = Path.Combine(temp.Path, "TestApp.AppImage");
        await ExecutePackagingCommand("appimage", output, "--arch x64");
        File.Exists(output).Should().BeTrue();
        File.Exists(output + ".zsync").Should().BeFalse();
    }

    [Fact]
    public async Task Can_create_Deb()
    {
        var output = Path.Combine(temp.Path, "TestApp.deb");
        await ExecutePackagingCommand("deb", output, "--arch x64");
        File.Exists(output).Should().BeTrue();
    }

    [Fact]
    public async Task Can_create_Rpm()
    {
        var output = Path.Combine(temp.Path, "TestApp.rpm");
        await ExecutePackagingCommand("rpm", output, "--arch x64");
        File.Exists(output).Should().BeTrue();
    }

    [Fact]
    public async Task Can_create_Exe()
    {
        var output = Path.Combine(temp.Path, "TestApp.exe");
        await ExecutePackagingCommand("exe", output, "--arch x64");
        File.Exists(output).Should().BeTrue();
    }

    [Theory]
    [InlineData(new string[] { }, "https://example.org/main.png", "https://example.org/settings.png")]
    [InlineData(new[] { "--screenshot", "https://example.org/one.png", "--screenshot", "https://example.org/two.png",
        "--screenshot-urls", "https://example.org/three.png", "https://example.org/four.png" },
        "https://example.org/one.png", "https://example.org/two.png", "https://example.org/three.png", "https://example.org/four.png")]
    public async Task From_project_uses_project_screenshots_unless_overridden(string[] arguments, params string[] expected)
    {
        var extracted = await PackAndExtractArchProject(projectPath, arguments);

        var component = XElement.Load(Path.Combine(extracted.FullName, "usr/share/metainfo/com.test.app.metainfo.xml"));
        component.Descendants("image").Select(image => image.Value).Should().Equal(expected);
    }

    [Theory]
    [InlineData("--screenshot", "", "--screenshot", "https://example.org/main.png")]
    [InlineData("--screenshot", "   ")]
    [InlineData("--screenshot", "https://example.org/main.png", "--screeshot", "https://example.org/settings.png")]
    public void Screenshot_arguments_reject_empty_values_and_unknown_options(params string[] arguments)
    {
        var command = AppImageCommand.GetCommand().Parse(["from-project", "--project", projectPath, "--output", "TestApp.AppImage", .. arguments]);

        command.Errors.Should().NotBeEmpty();
    }

    [Theory]
    [InlineData("MyLongApp")]
    [InlineData("nested/MyLongApp")]
    public async Task AppDir_launches_the_executable_that_was_requested(string executablePath)
    {
        var elf = new byte[64];
        new byte[] { 0x7F, (byte)'E', (byte)'L', (byte)'F', 2, 1 }.CopyTo(elf, 0);
        elf[16] = 2; // ET_EXEC
        elf[18] = 0x3E; // x86_64
        var publish = Directory.CreateDirectory(Path.Combine(temp.Path, "publish")).FullName;
        await File.WriteAllBytesAsync(Path.Combine(publish, "a-helper"), elf);
        Directory.CreateDirectory(Path.Combine(publish, "nested"));
        await File.WriteAllBytesAsync(Path.Combine(publish, executablePath), elf);
        var appDir = Path.Combine(temp.Path, "AppDir");

        await AppImageCommand.GetCommand()
            .Parse(["appdir", "--directory", publish, "--output-dir", appDir, "--executable-name", "MyLongApp", "--appId", "io.github.example.app"])
            .InvokeAsync();

        File.Exists(Path.Combine(appDir, "usr/bin", executablePath)).Should().BeTrue();
        (await File.ReadAllTextAsync(Path.Combine(appDir, "AppRun"))).Should().Contain($"$APPDIR/usr/bin/{executablePath}\"");
        var desktopEntry = await File.ReadAllTextAsync(Path.Combine(appDir, "io.github.example.app.desktop"));
        desktopEntry.Should().Contain($"Exec=\"/usr/bin/{executablePath}\"").And.Contain("StartupWMClass=MyLongApp");
    }

    [Fact]
    public async Task Deb_command_should_accept_issue_163_arguments_with_summary_and_comment()
    {
        var summary = "ServiceMonitor is a lightweight, configuration\u2011driven monitoring tool for webpages";
        var comment = "ServiceMonitor is a lightweight, configuration\u2011driven monitoring tool for webpages designed for Linux\u2011based systems (including QNAP NAS). It periodically checks a list of URLs and sends SMTP notifications when services become unreachable or return error states. The focus is on robustness, simplicity, and clean extensibility.";

        var command = DebCommand.GetCommand();
        var args = new[]
        {
            "--directory", "./publish/linux-x64",
            "--output", "./$(AppName)_$(version)_amd64.deb",
            "--application-name", "$(AppName)",
            "--summary", summary,
            "--comment", comment,
            "--homepage", "https://github.com/saigkill/ServiceMonitor",
            "--license", "MIT",
            "--is-terminal", "true",
            "--appId", "de.saschamanns.ServiceMonitor",
            "--version", "$(version)"
        };

        var parseResult = command.Parse(args);
        parseResult.Errors.Should().BeEmpty();
        parseResult.UnmatchedTokens.Should().BeEmpty();
    }

    [Fact]
    public async Task Can_create_and_verify_Dmg()
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
        {
            // Skip DMG test on non-macOS platforms if necessary, or ensure the tool supports cross-platform DMG creation (which it does via DmgHfsBuilder).
            // However, DmgHfsBuilder is cross-platform implementation in Zafiro/DotnetPackaging.
            // So this should run on Windows too.
        }

        var output = Path.Combine(temp.Path, "TestApp.dmg");
        // DMG usually requires RID to include the correct runtime details if not portable?
        // But from-project uses RID from args. Linux RID was used in other tests?
        // Let's use osx-x64 for DMG.
        await ExecutePackagingCommand("dmg", output, "--arch x64");
        File.Exists(output).Should().BeTrue();
        await ExecuteDmgVerifyCommand(output);
    }

    [Fact]
    public async Task Can_create_Dmg_with_info_plist()
    {
        var plistPath = Path.Combine(temp.Path, "Info.plist");
        File.WriteAllText(plistPath, """
<?xml version="1.0" encoding="UTF-8"?>
<plist version="1.0"><dict><key>CFBundleIdentifier</key><string>com.example.e2eplist</string></dict></plist>
""");

        var output = Path.Combine(temp.Path, "TestAppWithInfoPlist.dmg");
        await ExecutePackagingCommand("dmg", output, $"--arch x64 --vendor \"Example Vendor\" --info-plist \"{plistPath}\"");

        File.Exists(output).Should().BeTrue();
    }

    [Fact]
    public void Dmg_from_project_command_should_accept_info_plist()
    {
        var plistPath = Path.Combine(temp.Path, "Info.plist");
        File.WriteAllText(plistPath, """
<?xml version="1.0" encoding="UTF-8"?>
<plist version="1.0"><dict /></plist>
""");

        var command = DmgCommand.GetCommand();
        var args = new[]
        {
            "from-project",
            "--project", projectPath,
            "--output", Path.Combine(temp.Path, "TestApp.dmg"),
            "--arch", "x64",
            "--appId", "com.example.cli",
            "--version", "2.0.0",
            "--vendor", "Example Vendor",
            "--info-plist", plistPath
        };

        var parseResult = command.Parse(args);
        parseResult.Errors.Should().BeEmpty();
        parseResult.UnmatchedTokens.Should().BeEmpty();
    }

    [Fact]
    public void Dmg_from_project_command_should_accept_company_alias()
    {
        var command = DmgCommand.GetCommand();
        var args = new[]
        {
            "from-project",
            "--project", projectPath,
            "--output", Path.Combine(temp.Path, "TestApp.dmg"),
            "--arch", "x64",
            "--company", "Example Company"
        };

        var parseResult = command.Parse(args);
        parseResult.Errors.Should().BeEmpty();
        parseResult.UnmatchedTokens.Should().BeEmpty();
    }

    [Fact]
    public async Task Vendor_and_company_options_should_appear_once_in_help()
    {
        var commands = new[]
        {
            "exe --help",
            "exe from-directory --help",
            "exe from-project --help",
            "dmg from-project --help"
        };

        foreach (var command in commands)
        {
            var help = await ExecuteToolForOutput(command);
            CountOccurrences(help, "--vendor").Should().Be(1, command);
            CountOccurrences(help, "--company").Should().Be(1, command);
        }
    }

    private async Task<DirectoryInfo> PackAndExtractArchProject(string project, params string[] arguments)
    {
        var output = Path.Combine(temp.Path, "sample.pkg.tar.zst");
        var command = ArchCommand.GetCommand().Parse(["from-project", "--project", project, "--output", output, "--arch", "x64", .. arguments]);
        command.Errors.Should().BeEmpty();
        await command.InvokeAsync();

        var extracted = Directory.CreateDirectory(Path.Combine(temp.Path, "extracted"));
        await using var archive = new DecompressionStream(File.OpenRead(output));
        await TarFile.ExtractToDirectoryAsync(archive, extracted.FullName, overwriteFiles: false);
        return extracted;
    }

    private async Task ExecutePackagingCommand(string format, string outputPath, string extraArgs)
    {
        var toolProject = Path.Combine(repoRoot, "src", "DotnetPackaging.Tool", "DotnetPackaging.Tool.csproj");
        await Execute(
            "dotnet",
            $"run --project \"{toolProject}\" -- {format} from-project --project \"{projectPath}\" --output \"{outputPath}\" {extraArgs}",
            repoRoot);
    }

    private async Task ExecuteDmgVerifyCommand(string dmgPath)
    {
        var toolProject = Path.Combine(repoRoot, "src", "DotnetPackaging.Tool", "DotnetPackaging.Tool.csproj");
        await Execute(
            "dotnet",
            $"run --project \"{toolProject}\" -- dmg verify --file \"{dmgPath}\"",
            repoRoot);
    }

    private async Task<string> ExecuteToolForOutput(string arguments)
    {
        var toolProject = Path.Combine(repoRoot, "src", "DotnetPackaging.Tool", "DotnetPackaging.Tool.csproj");
        return await ExecuteForOutput(
            "dotnet",
            $"run --project \"{toolProject}\" -- {arguments}",
            repoRoot);
    }

    private static string GetRepositoryRoot()
    {
        var directory = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(directory))
        {
            var solutionPath = Path.Combine(directory, "DotnetPackaging.sln");
            if (File.Exists(solutionPath))
            {
                return directory;
            }

            directory = Directory.GetParent(directory)?.FullName ?? string.Empty;
        }

        throw new InvalidOperationException("Could not locate the repository root.");
    }

    private static async Task Execute(string fileName, string arguments, string workingDirectory)
    {
        _ = await ExecuteForOutput(fileName, arguments, workingDirectory);
    }

    private static async Task<string> ExecuteForOutput(string fileName, string arguments, string workingDirectory)
    {
        var startInfo = new ProcessStartInfo(fileName, arguments)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            WorkingDirectory = workingDirectory
        };

        // Build servers outlive the command and inherit its redirected output, so reading it to the end would wait for them.
        startInfo.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        startInfo.Environment["DOTNET_CLI_USE_MSBUILD_SERVER"] = "0";
        startInfo.Environment["UseSharedCompilation"] = "false";

        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException($"Unable to start '{fileName}'.");
        var stdOutTask = process.StandardOutput.ReadToEndAsync();
        var stdErrTask = process.StandardError.ReadToEndAsync();
        await Task.WhenAll(stdOutTask, stdErrTask, process.WaitForExitAsync());

        if (process.ExitCode != 0)
        {
            var stdOut = await stdOutTask;
            var stdErr = await stdErrTask;
            throw new XunitException(
                $"Command '{fileName} {arguments}' failed with exit code {process.ExitCode}.{Environment.NewLine}STDOUT:{Environment.NewLine}{stdOut}{Environment.NewLine}STDERR:{Environment.NewLine}{stdErr}");
        }

        return $"{await stdOutTask}{Environment.NewLine}{await stdErrTask}";
    }

    private static int CountOccurrences(string value, string search)
    {
        var count = 0;
        var index = 0;
        while ((index = value.IndexOf(search, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += search.Length;
        }

        return count;
    }

    public void Dispose()
    {
        temp.Dispose();
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "DotnetPackaging.E2E.Tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Path))
                {
                    Directory.Delete(Path, true);
                }
            }
            catch
            {
                // Ignore cleanup failures
            }
        }
    }
}
