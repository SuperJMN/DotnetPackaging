using System.IO.Abstractions;
using System.Text;
using System.Text.Json;
using CSharpFunctionalExtensions;
using DotnetPackaging.AppImage.Core;
using FluentAssertions;
using Zafiro.DivineBytes;
using Zafiro.DivineBytes.System.IO;
using Zafiro.DivineBytes.Unix;

namespace DotnetPackaging.AppImage.Tests;

public class CreateAppImage
{
    private const string RuntimeText = "THIS IS A RUNTIME";

    // An AppImage is its runtime followed by a SquashFS image, whose superblock starts with "hsqs".
    private static readonly byte[] SquashFsMagic = "hsqs"u8.ToArray();

    [Fact]
    public async Task Create_testing_appimage()
    {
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
            from rt in Result.Success(new Runtime(ByteSource.FromString(RuntimeText), Architecture.All))
            from rootContainer in containerResult
            from unixDir in Result.Try(() => rootContainer.ToUnixDirectory())
            select new AppImageContainer(rt, unixDir);

        var bytes = await appImage
            .Bind(x => x.ToByteSource())
            .Bind(source => source.ReadAll());

        bytes.Should().Succeed();
        ShouldBeRuntimeFollowedBySquashFs(bytes.Value);
    }

    [Fact]
    public async Task Create_compliant_appimage()
    {
        var fileSystem = new FileSystem();
        var files = new DirectoryContainer(fileSystem.DirectoryInfo.New("TestFiles/Minimal"));
        var root = files.AsRoot();

        var builder = new AppImageFactory(new FixedRuntimeProvider());
        var appImage = builder
            .Create(root, TestMetadata.Create("com.superjmn.sampleapp", "Sample App", "sampleapp"), TestMetadata.Executable(root), Architecture.X64);

        var bytes = await appImage
            .Bind(x => x.ToByteSource())
            .Bind(source => source.ReadAll());

        bytes.Should().Succeed();
        ShouldBeRuntimeFollowedBySquashFs(bytes.Value);
    }

    private static void ShouldBeRuntimeFollowedBySquashFs(byte[] appImage)
    {
        var runtime = Encoding.UTF8.GetBytes(RuntimeText);
        appImage.Take(runtime.Length).Should().Equal(runtime);
        appImage.Skip(runtime.Length).Take(SquashFsMagic.Length).Should().Equal(SquashFsMagic);
    }

    private sealed class FixedRuntimeProvider : IRuntimeProvider
    {
        public Task<Result<IRuntime>> Create(Architecture architecture)
        {
            return Task.FromResult(Result.Success<IRuntime>(new Runtime(ByteSource.FromString(RuntimeText), architecture)));
        }
    }
}
