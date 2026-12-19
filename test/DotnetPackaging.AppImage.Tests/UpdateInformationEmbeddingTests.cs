using System.Text;
using CSharpFunctionalExtensions;
using FluentAssertions;
using Zafiro.DivineBytes;

namespace DotnetPackaging.AppImage.Tests;

public class UpdateInformationEmbeddingTests
{
    private const string GitHubUpdateInformation = "gh-releases-zsync|SuperJMN|Sample|latest|Sample-*-x86_64.AppImage.zsync";

    [Theory]
    [InlineData(32)]
    [InlineData(64)]
    public async Task Pack_writes_the_update_information_at_the_file_offset_of_the_upd_info_section(int bits)
    {
        var runtime = SyntheticElf.Create(bits);
        var metadata = MetadataWith(GitHubUpdateInformation);

        var appImage = await PackAndReadAll(runtime.Bytes, metadata);

        appImage.Take(runtime.Bytes.Length).Should().Equal(runtime.WithSectionStartingWith(Encoding.UTF8.GetBytes(GitHubUpdateInformation + "\0")));
    }

    [Fact]
    public async Task Pack_leaves_the_runtime_untouched_without_update_information()
    {
        var runtime = SyntheticElf.Create(64);

        var appImage = await PackAndReadAll(runtime.Bytes, new AppImagePackagerMetadata());

        appImage.Take(runtime.Bytes.Length).Should().Equal(runtime.Bytes);
    }

    [Fact]
    public async Task Pack_rejects_a_digest_slot_too_small_to_hold_the_checksum()
    {
        var runtime = SyntheticElf.Create(64, sectionName: ".digest_md5", sectionSize: 15);

        var result = await Pack(runtime.Bytes, new AppImagePackagerMetadata());

        result.Should().Fail().Which.Should().Contain(".digest_md5");
    }

    [Fact]
    public async Task Pack_fails_when_the_runtime_has_no_upd_info_section()
    {
        var runtime = SyntheticElf.Create(64, sectionName: ".other_info");

        var result = await Pack(runtime.Bytes, MetadataWith(GitHubUpdateInformation));

        result.Should().Fail().Which.Should().Contain(".upd_info");
    }

    [Fact]
    public async Task Pack_fails_when_the_update_information_and_its_terminating_nul_do_not_fit_in_the_section()
    {
        var runtime = SyntheticElf.Create(64, sectionSize: 32);
        var exactlySectionLong = "zsync|https://example.com/" + new string('a', 32 - "zsync|https://example.com/".Length);

        var result = await Pack(runtime.Bytes, MetadataWith(exactlySectionLong));

        result.Should().Fail().Which.Should().Contain(".upd_info");
    }

    [Fact]
    public async Task Pack_fills_a_section_exactly_when_the_string_and_its_nul_fit()
    {
        var runtime = SyntheticElf.Create(32, sectionSize: 32);
        var oneShorterThanSection = "zsync|https://example.com/" + new string('a', 31 - "zsync|https://example.com/".Length);

        var appImage = await PackAndReadAll(runtime.Bytes, MetadataWith(oneShorterThanSection));

        appImage.Take(runtime.Bytes.Length).Should().Equal(runtime.WithSectionStartingWith(Encoding.UTF8.GetBytes(oneShorterThanSection + "\0")));
    }

    private static AppImagePackagerMetadata MetadataWith(string updateInformation)
    {
        var metadata = new AppImagePackagerMetadata();
        metadata.AppImageOptions.UpdateInformation = UpdateInformation.Parse(updateInformation).Value;
        return metadata;
    }

    private static async Task<byte[]> PackAndReadAll(byte[] runtime, AppImagePackagerMetadata metadata)
    {
        var result = await Pack(runtime, metadata).Bind(source => source.ReadAll());
        return result.Should().Succeed().Subject;
    }

    private static Task<Result<IByteSource>> Pack(byte[] runtime, AppImagePackagerMetadata metadata)
    {
        return new AppImagePackager(new FakeRuntimeProvider(runtime)).Pack(ApplicationRoot(), metadata);
    }

    // An application whose only file is an x86_64 ELF executable
    private static IContainer ApplicationRoot()
    {
        var root = new Dictionary<string, IByteSource>
        {
            ["SampleApp"] = ByteSource.FromBytes(SyntheticElf.Create(64).Bytes),
        }.ToRootContainer();

        return root.Should().Succeed().Subject;
    }
}
