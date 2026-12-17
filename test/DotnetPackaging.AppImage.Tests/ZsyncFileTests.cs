using System.Security.Cryptography;
using CSharpFunctionalExtensions;
using FluentAssertions;
using Zafiro.DivineBytes;

namespace DotnetPackaging.AppImage.Tests;

// The expected files were made once with zsyncmake 0.6.2: see TestFiles/Zsync/README.md
public class ZsyncFileTests
{
    private const string FileName = "Sample-x86_64.AppImage";

    [Theory]
    [InlineData(0)]
    [InlineData(1000)]
    [InlineData(4096)]
    [InlineData(10000)]
    [InlineData(1048577)]
    public async Task Create_matches_zsyncmake(int length)
    {
        var zsync = await ZsyncFile.Create(LcgBytes.Source(length), FileName).Bind(source => source.ReadAll());

        zsync.Should().Succeed().Which.Should().Equal(await File.ReadAllBytesAsync($"TestFiles/Zsync/lcg-{length}.zsync"));
    }

    [Fact]
    public async Task Create_matches_zsyncmake_with_4096_byte_blocks_for_files_of_100_MB_or_more()
    {
        // zsyncmake's output for these 100000001 bytes is 171082 bytes long, so only its SHA-256 is kept
        var zsync = await ZsyncFile.Create(LcgBytes.Source(100_000_001), FileName).Bind(source => source.ReadAll());

        Convert.ToHexStringLower(SHA256.HashData(zsync.Should().Succeed().Subject))
            .Should().Be("723ec73f679baf7c5fc259f1ce38f647e5a9c0b7870323beb97f8dcc544db817");
    }

    [Fact]
    public async Task Create_reads_sources_whose_length_is_unknown()
    {
        var zsync = await ZsyncFile.Create(LcgBytes.SourceOfUnknownLength(10000), FileName).Bind(source => source.ReadAll());

        zsync.Should().Succeed().Which.Should().Equal(await File.ReadAllBytesAsync("TestFiles/Zsync/lcg-10000.zsync"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("Sample\n.AppImage")]
    [InlineData("artifacts/Sample-x86_64.AppImage")]
    public async Task Create_rejects_names_that_are_not_file_names(string fileName)
    {
        var zsync = await ZsyncFile.Create(LcgBytes.Source(1000), fileName);

        zsync.Should().Fail();
    }

    [Fact]
    public async Task Create_fails_when_the_source_cannot_be_read()
    {
        var zsync = await ZsyncFile.Create(ByteSource.Failed("disk on fire"), FileName);

        zsync.Should().Fail();
    }
}
