using System.IO.Abstractions;
using System.Text.Json;
using CSharpFunctionalExtensions;
using DotnetPackaging.AppImage.Core;
using DotnetPackaging.AppImage.Metadata;
using FluentAssertions;
using Zafiro.DivineBytes;
using Zafiro.DivineBytes.System.IO;
using Zafiro.DivineBytes.Unix;

namespace DotnetPackaging.AppImage.Tests;

public class CreateAppImage
{
    [Fact]
    public async Task Create_testing_appimage()
    {
        using var output = new TemporaryFile();
        var containerResult = new Dictionary<string, IByteSource>()
        {
            ["home/jmn/Desktop/Hola.txt"] = ByteSource.FromString("Contents"),
            ["home/jmn/config.json"] = ByteSource.FromString(JsonSerializer.Serialize(new MyClass()
            {
                Name = "JMN",
                Value = 42,
            })),
            ["Sample.md"] = ByteSource.FromString("**This is a sample file**"),
        }.ToRootContainer(); // Use root container without artificial name

        var appImage =
            from rt in Result.Success(new Runtime(ByteSource.FromString("THIS IS A RUNTIME"), Architecture.All))
            from rootContainer in containerResult
            from unixDir in Result.Try(() => rootContainer.ToUnixDirectory())
            select new AppImageContainer(rt, unixDir);

        Result save = await appImage
            .Bind(x => x.ToByteSource())
            .Bind(source => source.WriteTo(output.Path));

        save.Should().Succeed();
        new FileInfo(output.Path).Length.Should().BePositive();
    }

    [Fact]
    public async Task Create_compliant_appimage()
    {
        using var output = new TemporaryFile();
        var fileSystem = new FileSystem();
        var files = new DirectoryContainer(fileSystem.DirectoryInfo.New("TestFiles/Minimal"));
        var root = files.AsRoot();

        var builder = new AppImageFactory();
        var appImage = builder
            .Create(root, new AppImageMetadata("com.superjmn.sampleapp", "Sample App", "sampleapp"));

        var save = await appImage
            .Bind(x => x.ToByteSource())
            .Bind(source => source.WriteTo(output.Path));

        save.Should().Succeed();
        new FileInfo(output.Path).Length.Should().BePositive();
    }

    private sealed class TemporaryFile : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"{Guid.NewGuid():N}.appimage");

        public void Dispose()
        {
            File.Delete(Path);
        }
    }
}
