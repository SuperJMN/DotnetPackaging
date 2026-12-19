using DotnetPackaging.AppImage.Core;
using FluentAssertions;

namespace DotnetPackaging.AppImage.Tests;

public class AppImageDigestTests
{
    [Fact]
    public void Uses_the_last_matching_section_header_even_when_its_file_offset_is_lower()
    {
        var runtime = SyntheticElf.WithSections(64, (".digest_md5", 0x2100, 16), (".digest_md5", 0x1900, 16)).Bytes;
        var expected = runtime.ToArray();
        // appimage_type2_digest_md5 from appimagetool 11d54c9 on this runtime followed by the three bytes below.
        Convert.FromHexString("808dde881f0ddb3e2ccf882575c3f0ae").CopyTo(expected, 0x1900);

        var result = AppImageDigest.Embed(runtime, [1, 2, 3]);

        result.Should().Succeed();
        runtime.Should().Equal(expected);
    }

    // Checksums from appimage_type2_digest_md5 in AppImage/appimagetool 11d54c9, run on the
    // concatenated bytes below. Each layout preserves the section offsets modulo 4096 of
    // one type 2 runtime (x86_64, aarch64, armhf, i686), including sections sharing a block.
    [Theory]
    [InlineData(64, 0x1900, "9ade9d29fd8170e832ea11250835d735")]
    [InlineData(64, 0x1910, "f4b6a78fc7a3d85e62cd979e22a16e85")]
    [InlineData(32, 0x1ef4, "a576b810c14bd3e1fc61ca3a7b3af989")]
    [InlineData(32, 0x1efc, "457bb31cc87efff8efa640639ea1d9c3")]
    public void Embeds_the_appimagetool_checksum(int bits, int offset, string checksum)
    {
        var runtime = SyntheticElf.WithSections(bits,
            (".digest_md5", offset, 16),
            (".upd_info", offset + 16, 1024),
            (".sha256_sig", offset + 1040, 1024),
            (".sig_key", offset + 2064, 8192)).Bytes;
        var payload = Enumerable.Range(0, 16384).Select(i => (byte)(i % 251)).ToArray();
        var expected = runtime.ToArray();
        Convert.FromHexString(checksum).CopyTo(expected, offset);

        var result = AppImageDigest.Embed(runtime, payload);

        result.Should().Succeed();
        runtime.Should().Equal(expected);
    }
}
