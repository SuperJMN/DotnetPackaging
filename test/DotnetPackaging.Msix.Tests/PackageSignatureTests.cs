using System.Formats.Asn1;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CSharpFunctionalExtensions;
using DotnetPackaging.Msix;
using DotnetPackaging.Msix.Core.Manifest;
using Xunit;
using Zafiro.DivineBytes;
using File = System.IO.File;

namespace MsixPackaging.Tests;

/// <summary>
/// What Windows checks before it installs a signed package.
/// </summary>
public class PackageSignatureTests
{
    private const string Publisher = "CN=Test Publisher, O=Test";
    private const int CentralDirectoryEntrySize = 46;
    private const int Zip64RecordSize = 56;
    private const int Zip64LocatorSize = 20;
    private const int EndRecordSize = 22;

    [Fact]
    public async Task Signature_covers_every_part_of_the_package()
    {
        var package = await Pack(Files(), new SigningOptions());

        var digest = ReadDigest(package);

        Assert.Equal(ExpectedDigest(package), digest);
    }

    [Fact]
    public async Task Signature_is_made_with_the_certificate_and_names_the_msix_verifier()
    {
        var package = await Pack(Files(), new SigningOptions());

        var cms = ReadSignature(package);

        cms.CheckSignature(verifySignatureOnly: true);
        Assert.Equal(Publisher, cms.SignerInfos[0].Certificate!.Subject);
        Assert.Equal(Convert.FromHexString("4BDFC50A07CEE24DB76E23C839A09FD1"), ReadSipIdentifier(cms));
    }

    // Verified with signtool on Windows: it answers 0x80096010 (bad digest) to a signature followed by a data descriptor
    [Fact]
    public async Task Signature_entry_has_its_sizes_in_the_header()
    {
        var package = await Pack(Files(), new SigningOptions());

        var name = package.AsSpan().IndexOf("AppxSignature.p7x"u8);
        var header = package.AsSpan(name - 30, 30);
        using var zip = new ZipArchive(new MemoryStream(package));
        var entry = zip.GetEntry("AppxSignature.p7x")!;

        Assert.Equal(0, BitConverter.ToInt16(header[6..]));
        Assert.Equal(entry.Crc32, BitConverter.ToUInt32(header[14..]));
        Assert.Equal(entry.CompressedLength, BitConverter.ToUInt32(header[18..]));
        Assert.Equal(entry.Length, BitConverter.ToUInt32(header[22..]));
    }

    [Fact]
    public async Task Content_types_declare_the_signature()
    {
        var package = await Pack(Files(), new SigningOptions());

        Assert.Contains(
            "<Override PartName=\"/AppxSignature.p7x\" ContentType=\"application/vnd.ms-appx.signature\" />",
            Encoding.UTF8.GetString(ReadEntry(package, "[Content_Types].xml")));
    }

    [Fact]
    public async Task Certificate_of_another_publisher_is_rejected()
    {
        var pfx = CreatePfx("CN=Somebody Else");

        var result = await new MsixPackager().Pack(Files(), Metadata(), new SigningOptions { PfxPath = pfx });

        Assert.True(result.IsFailure);
        Assert.Contains("CN=Somebody Else", result.Error);
    }

    [Fact]
    public async Task Unreachable_timestamp_server_chosen_by_the_caller_is_an_error()
    {
        var signing = new SigningOptions { PfxPath = CreatePfx(Publisher), TimestampUrl = "http://127.0.0.1:1" };

        var result = await new MsixPackager().Pack(Files(), Metadata(), signing)
            .Bind(package => package.WriteTo(new MemoryStream()));

        Assert.True(result.IsFailure);
        Assert.Contains("timestamping failed", result.Error);
    }

    [Fact]
    public async Task Disabled_timestamp_does_not_need_the_server()
    {
        var signing = new SigningOptions { PfxPath = CreatePfx(Publisher), EnableTimestamp = false, TimestampUrl = "http://127.0.0.1:1" };

        var package = await Pack(Files(), signing);

        Assert.Equal(ExpectedDigest(package), ReadDigest(package));
    }

    private static IContainer Files() => new RootContainer(
        [new Resource("App.exe", ByteSource.FromBytes(new byte[200_000])), new Resource("data.bin", ByteSource.FromString("data"))],
        []);

    private static AppManifestMetadata Metadata() => new() { Publisher = Publisher, Executable = "App.exe", ProcessorArchitecture = "x64" };

    private static async Task<byte[]> Pack(IContainer files, SigningOptions signing)
    {
        var result = await new MsixPackager().Pack(files, Metadata(), signing).Bind(package => package.ReadAll());
        Assert.True(result.IsSuccess, result.IsFailure ? result.Error : "");
        return result.Value;
    }

    private static string CreatePfx(string subject)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(1));
        var path = System.IO.Path.Combine(Directory.CreateTempSubdirectory("msix-pfx-").FullName, "test.pfx");
        File.WriteAllBytes(path, certificate.Export(X509ContentType.Pfx));
        return path;
    }

    private static SignedCms ReadSignature(byte[] package)
    {
        var signature = ReadEntry(package, "AppxSignature.p7x");
        Assert.Equal("PKCX", Encoding.ASCII.GetString(signature, 0, 4));
        var cms = new SignedCms();
        cms.Decode(signature[4..]);
        return cms;
    }

    private static byte[] ReadDigest(byte[] package)
    {
        var content = new AsnReader(ReadSignature(package).ContentInfo.Content, AsnEncodingRules.DER).ReadSequence();
        content.ReadSequence();
        var digestInfo = content.ReadSequence();
        digestInfo.ReadSequence();
        return digestInfo.ReadOctetString();
    }

    private static byte[] ReadSipIdentifier(SignedCms cms)
    {
        var type = new AsnReader(cms.ContentInfo.Content, AsnEncodingRules.DER).ReadSequence().ReadSequence();
        type.ReadObjectIdentifier();
        var sipInfo = type.ReadSequence();
        sipInfo.ReadInteger();
        return sipInfo.ReadOctetString();
    }

    // The digests are of the package without its signature, so this removes it: its local entry is the last one, and so is
    // its record in the central directory
    private static byte[] ExpectedDigest(byte[] package)
    {
        var trailerSize = Zip64RecordSize + Zip64LocatorSize + EndRecordSize;
        var trailer = package[^trailerSize..];
        var entryCount = BitConverter.ToInt64(trailer, 24);
        var directorySize = BitConverter.ToInt64(trailer, 40);
        var directoryStart = (int)BitConverter.ToInt64(trailer, 48);
        var recordSize = CentralDirectoryEntrySize + "AppxSignature.p7x".Length;
        var record = package.AsSpan(package.Length - trailerSize - recordSize, recordSize);
        var signatureStart = BitConverter.ToInt32(record[42..]);

        BitConverter.TryWriteBytes(trailer.AsSpan(24), entryCount - 1);
        BitConverter.TryWriteBytes(trailer.AsSpan(32), entryCount - 1);
        BitConverter.TryWriteBytes(trailer.AsSpan(40), directorySize - recordSize);
        BitConverter.TryWriteBytes(trailer.AsSpan(48), (long)signatureStart);
        BitConverter.TryWriteBytes(trailer.AsSpan(Zip64RecordSize + 8), signatureStart + directorySize - recordSize);
        byte[] directory = [..package.AsSpan(directoryStart, (int)directorySize - recordSize), ..trailer];

        return
        [
            .."APPX"u8,
            .."AXPC"u8, ..SHA256.HashData(package.AsSpan(0, signatureStart)),
            .."AXCD"u8, ..SHA256.HashData(directory),
            .."AXCT"u8, ..SHA256.HashData(ReadEntry(package, "[Content_Types].xml")),
            .."AXBM"u8, ..SHA256.HashData(ReadEntry(package, "AppxBlockMap.xml"))
        ];
    }

    private static byte[] ReadEntry(byte[] package, string name)
    {
        using var zip = new ZipArchive(new MemoryStream(package));
        using var stream = zip.GetEntry(name)!.Open();
        using var content = new MemoryStream();
        stream.CopyTo(content);
        return content.ToArray();
    }
}
