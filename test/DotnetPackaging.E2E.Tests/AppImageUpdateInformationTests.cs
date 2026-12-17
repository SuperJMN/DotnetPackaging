using System.Diagnostics;
using System.Security.Cryptography;
using DotnetPackaging.Tool.Commands;
using FluentAssertions;

namespace DotnetPackaging.E2E.Tests;

public class AppImageUpdateInformationTests : IDisposable
{
    private const string UpdateInformation = "gh-releases-zsync|example|sample|latest|Sample-*-x86_64.AppImage.zsync";

    private readonly string root = Path.Combine(Path.GetTempPath(), "DotnetPackaging.E2E.Tests", Guid.NewGuid().ToString("N"));

    public AppImageUpdateInformationTests()
    {
        Directory.CreateDirectory(root);
    }

    [Fact]
    public async Task From_directory_embeds_the_update_information_and_writes_the_zsync_file()
    {
        var output = Path.Combine(root, "Sample-x86_64.AppImage");

        await Invoke("from-directory", "--directory", CreatePublishDirectory(), "--output", output, "--update-information", UpdateInformation);

        (await ReportedUpdateInformation(output)).Should().Be(UpdateInformation);
        (await ZsyncHeader(output)).Should().ContainAll(DescriptionOf(output));
    }

    [Fact]
    public async Task Legacy_directory_command_embeds_the_update_information_and_writes_the_zsync_file()
    {
        var output = Path.Combine(root, "Sample-x86_64.AppImage");

        await Invoke("--directory", CreatePublishDirectory(), "--output", output, "--update-information", UpdateInformation);

        (await ReportedUpdateInformation(output)).Should().Be(UpdateInformation);
        (await ZsyncHeader(output)).Should().ContainAll(DescriptionOf(output));
    }

    [Fact]
    public async Task From_appdir_embeds_the_update_information_and_writes_the_zsync_file()
    {
        var appDir = Path.Combine(root, "AppDir");
        await Invoke("appdir", "--directory", CreatePublishDirectory(), "--output-dir", appDir, "--executable-name", "sample");
        var output = Path.Combine(root, "Sample-x86_64.AppImage");

        await Invoke("from-appdir", "--directory", appDir, "--output", output, "--update-information", UpdateInformation);

        (await ReportedUpdateInformation(output)).Should().Be(UpdateInformation);
        (await ZsyncHeader(output)).Should().ContainAll(DescriptionOf(output));
    }

    [Fact]
    public async Task From_project_embeds_the_update_information_and_writes_the_zsync_file()
    {
        var output = Path.Combine(root, "TestApp-x86_64.AppImage");

        await Invoke("from-project", "--project", TestProjectPath(), "--output", output, "--arch", "x64", "--update-information", UpdateInformation);

        (await ReportedUpdateInformation(output)).Should().Be(UpdateInformation);
        (await ZsyncHeader(output)).Should().ContainAll(DescriptionOf(output));
    }

    [Fact]
    public async Task Without_update_information_no_zsync_file_is_written()
    {
        var output = Path.Combine(root, "Sample-x86_64.AppImage");

        await Invoke("from-directory", "--directory", CreatePublishDirectory(), "--output", output);

        File.Exists(output).Should().BeTrue();
        File.Exists(output + ".zsync").Should().BeFalse();
    }

    [Theory]
    [InlineData("from-directory", "--directory")]
    [InlineData("from-appdir", "--directory")]
    [InlineData("from-project", "--project")]
    public void Malformed_update_information_is_rejected_by_the_command_line(string subcommand, string inputOption)
    {
        var parseResult = AppImageCommand.GetCommand().Parse([subcommand, inputOption, root, "--output", Path.Combine(root, "Sample.AppImage"), "--update-information", "zsync|"]);

        parseResult.Errors.Should().ContainSingle().Which.Message.Should().Contain("--update-information");
    }

    public void Dispose()
    {
        Directory.Delete(root, true);
    }

    private string CreatePublishDirectory()
    {
        var elf = new byte[64];
        new byte[] { 0x7F, (byte)'E', (byte)'L', (byte)'F', 2, 1 }.CopyTo(elf, 0);
        elf[16] = 2; // ET_EXEC
        elf[18] = 0x3E; // x86_64
        var publish = Directory.CreateDirectory(Path.Combine(root, "publish")).FullName;
        File.WriteAllBytes(Path.Combine(publish, "sample"), elf);
        return publish;
    }

    private static async Task Invoke(params string[] arguments)
    {
        await AppImageCommand.GetCommand().Parse(arguments).InvokeAsync();
    }

    private static async Task<string> ReportedUpdateInformation(string appImage)
    {
        File.SetUnixFileMode(appImage, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var startInfo = new ProcessStartInfo(appImage, "--appimage-updateinformation")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        using var process = Process.Start(startInfo)!;
        var output = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        return output.TrimEnd('\n');
    }

    private static Task<string> ZsyncHeader(string appImage)
    {
        return File.ReadAllTextAsync(appImage + ".zsync", System.Text.Encoding.Latin1);
    }

    private static string[] DescriptionOf(string appImage)
    {
        var name = Path.GetFileName(appImage);
        var bytes = File.ReadAllBytes(appImage);
        var sha1 = Convert.ToHexStringLower(SHA1.HashData(bytes));
        return [$"\nFilename: {name}\n", $"\nLength: {bytes.Length}\n", $"\nURL: {name}\n", $"\nSHA-1: {sha1}\n\n"];
    }

    private static string TestProjectPath()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(directory!.FullName, "DotnetPackaging.sln")))
        {
            directory = directory.Parent;
        }

        return Path.Combine(directory.FullName, "test", "test-input", "TestApp", "TestApp.csproj");
    }
}
