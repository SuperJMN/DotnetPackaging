using System.Diagnostics;
using CSharpFunctionalExtensions;
using DotnetPackaging;
using Serilog.Core;
using Zafiro.DivineBytes;
using Path = System.IO.Path;

namespace DotnetPackaging.Deb.Tests;

public class DesktopEntryGeneratorTests
{
    [Fact]
    public async Task Leading_spaces_in_string_values_and_list_items_are_escaped()
    {
        var metadata = CreateMetadata(" Leading App") with
        {
            Comment = Maybe.From("  Two leading spaces and interior space"),
            Keywords = Maybe.From<IEnumerable<string>>([" first", "  second", "semi;colon"]),
            StartupWmClass = Maybe.From("\t Tab then space"),
            Vendor = Maybe.From(" \t Space tab space"),
            Categories = Maybe.From(new Categories(MainCategory.Utility)),
        };

        var content = await GenerateText(
            metadata,
            "/opt/app/app",
            Maybe<string>.None,
            ("X-Custom", " custom value"));

        content.Should().Be(
            "[Desktop Entry]\n"
            + "Type=Application\n"
            + "Name=\\sLeading App\n"
            + "Comment=\\s\\sTwo leading spaces and interior space\n"
            + "Exec=\"/opt/app/app\"\n"
            + "Terminal=false\n"
            + "Categories=Utility;\n"
            + "Keywords=\\sfirst;\\s\\ssecond;semi\\;colon;\n"
            + "StartupWMClass=\\t\\sTab then space\n"
            + "X-Developer-Name=\\s\\t\\sSpace tab space\n"
            + "X-Custom=\\scustom value\n");
    }

    [Fact]
    public async Task Icon_value_applies_string_level_escaping()
    {
        var metadata = CreateMetadata("Sample App") with
        {
            Categories = Maybe.From(new Categories(MainCategory.Utility)),
        };

        var content = await GenerateText(
            metadata,
            "/opt/app/app",
            Maybe.From(" my\\icon\nline\tname\rend"));

        content.Split('\n').Should().Contain("Icon=\\smy\\\\icon\\nline\\tname\\rend");
    }

    [Fact]
    public async Task Exec_escapes_quoted_argument_characters_and_percent_signs()
    {
        var metadata = CreateMetadata("Sample App") with
        {
            Categories = Maybe.From(new Categories(MainCategory.Utility)),
        };

        var content = await GenerateText(
            metadata,
            "/opt/my app/a\"b$c`d\\e%f",
            Maybe<string>.None);

        content.Split('\n').Should().Contain("Exec=\"/opt/my app/a\\\\\"b\\\\$c\\\\`d\\\\\\\\e%%f\"");
    }

    [Fact]
    public async Task Exec_escapes_control_characters_at_string_level()
    {
        var metadata = CreateMetadata("Sample App") with
        {
            Categories = Maybe.From(new Categories(MainCategory.Utility)),
        };

        var content = await GenerateText(
            metadata,
            "/opt/app/a\nb\tc\rd",
            Maybe<string>.None);

        content.Split('\n').Should().Contain("Exec=\"/opt/app/a\\nb\\tc\\rd\"");
    }

    [SkippableFact]
    public async Task Generated_desktop_entry_with_escaped_values_passes_desktop_file_validate()
    {
        var validator = FindExecutable("desktop-file-validate");
        Skip.If(validator is null, "desktop-file-validate is not installed.");

        var metadata = CreateMetadata(" Leading App") with
        {
            Comment = Maybe.From("  Leading comment\nSecond line"),
            Keywords = Maybe.From<IEnumerable<string>>([" first", "a;b"]),
            StartupWmClass = Maybe.From(" leading-class"),
            Vendor = Maybe.From(" Leading Vendor"),
            Categories = Maybe.From(new Categories(MainCategory.Utility)),
        };

        var source = DesktopEntryGenerator.Generate(
            metadata,
            "/opt/my app/a\"b$c`d\\e%f",
            Maybe.From(" my\\icon\tname"),
            Logger.None);
        var bytes = await source.ReadAll();
        bytes.IsSuccess.Should().BeTrue(bytes.IsFailure ? bytes.Error : string.Empty);

        var desktopPath = Path.Combine(Path.GetTempPath(), $"dotnetpackaging-{Guid.NewGuid():N}.desktop");
        try
        {
            await File.WriteAllBytesAsync(desktopPath, bytes.Value);

            var startInfo = new ProcessStartInfo
            {
                FileName = validator,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            startInfo.ArgumentList.Add(desktopPath);

            using var process = Process.Start(startInfo);
            process.Should().NotBeNull();

            var stdout = process!.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();

            var output = $"{await stdout}{await stderr}".Trim();
            process.ExitCode.Should().Be(0, output);
        }
        finally
        {
            if (File.Exists(desktopPath))
            {
                File.Delete(desktopPath);
            }
        }
    }

    private static string? FindExecutable(string name)
    {
        var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        return path
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Concat(["/usr/bin", "/bin"])
            .Distinct()
            .Select(directory => Path.Combine(directory, name))
            .FirstOrDefault(File.Exists);
    }

    private static PackageMetadata CreateMetadata(string name) =>
        new(name, Architecture.X64, isTerminal: false, package: "sample-app", version: "1.0.0")
        {
            Name = name,
            Architecture = Architecture.X64,
            Package = "sample-app",
            Version = "1.0.0",
            ModificationTime = DateTimeOffset.UnixEpoch,
        };

    private static async Task<string> GenerateText(
        PackageMetadata metadata,
        string executablePath,
        Maybe<string> iconName,
        params (string Key, string Value)[] formatKeys)
    {
        var source = DesktopEntryGenerator.Generate(metadata, executablePath, iconName, Logger.None, formatKeys);
        var bytes = await source.ReadAll();
        bytes.IsSuccess.Should().BeTrue(bytes.IsFailure ? bytes.Error : string.Empty);
        return Encoding.UTF8.GetString(bytes.Value);
    }
}
