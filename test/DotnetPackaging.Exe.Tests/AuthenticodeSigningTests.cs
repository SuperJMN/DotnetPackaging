using System.Buffers.Binary;
using System.Formats.Asn1;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using CSharpFunctionalExtensions;
using DotnetPackaging.Exe.Installer.Core;
using DotnetPackaging.Exe.Signing;
using FluentAssertions;
using Zafiro.DivineBytes;
using ExeInstallerMetadata = DotnetPackaging.Exe.Metadata.InstallerMetadata;

namespace DotnetPackaging.Exe.Tests;

public class AuthenticodeSigningTests
{
    private static byte[] CreateMinimalPe(int totalSize = 512)
    {
        // Build a minimal PE32+ (x64) that is valid for our parser and signer.
        // DOS header (64) + PE signature (4) + COFF header (20) + Optional header (240) + 1 Section header (40) = 368 bytes
        var pe = new byte[totalSize];

        // DOS header
        pe[0] = 0x4D; pe[1] = 0x5A; // MZ
        BinaryPrimitives.WriteInt32LittleEndian(pe.AsSpan(0x3C), 64); // e_lfanew -> PE starts at 64

        // PE signature
        pe[64] = 0x50; pe[65] = 0x45; pe[66] = 0x00; pe[67] = 0x00;

        // COFF header (20 bytes at offset 68)
        BinaryPrimitives.WriteUInt16LittleEndian(pe.AsSpan(68), 0x8664); // Machine: AMD64
        BinaryPrimitives.WriteUInt16LittleEndian(pe.AsSpan(70), 1);      // NumberOfSections: 1
        BinaryPrimitives.WriteUInt16LittleEndian(pe.AsSpan(84), 240);    // SizeOfOptionalHeader

        // Optional header (starts at offset 88)
        BinaryPrimitives.WriteUInt16LittleEndian(pe.AsSpan(88), 0x20B); // Magic: PE32+
        BinaryPrimitives.WriteInt32LittleEndian(pe.AsSpan(88 + 60), 368); // SizeOfHeaders
        BinaryPrimitives.WriteInt32LittleEndian(pe.AsSpan(196), 16); // NumberOfRvaAndSizes

        // Section header (at offset 88+240 = 328, 40 bytes)
        pe[328] = (byte)'.'; pe[329] = (byte)'t'; pe[330] = (byte)'e'; pe[331] = (byte)'x'; pe[332] = (byte)'t';
        BinaryPrimitives.WriteInt32LittleEndian(pe.AsSpan(328 + 8), 128);  // VirtualSize
        BinaryPrimitives.WriteInt32LittleEndian(pe.AsSpan(328 + 12), 0x1000); // VirtualAddress
        BinaryPrimitives.WriteInt32LittleEndian(pe.AsSpan(328 + 16), 128); // SizeOfRawData
        BinaryPrimitives.WriteInt32LittleEndian(pe.AsSpan(328 + 20), 368); // PointerToRawData

        // Fill section and any trailing overlay bytes
        for (int i = 368; i < totalSize; i++) pe[i] = (byte)(i & 0xFF);

        return pe;
    }

    private static X509Certificate2 CreateTestCertificate(string subject = "CN=Test Code Signing")
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, false));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new("1.3.6.1.5.5.7.3.3") }, false));
        var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));
        return X509CertificateLoader.LoadPkcs12(cert.Export(X509ContentType.Pfx), null, X509KeyStorageFlags.Exportable);
    }

    private static SignedCms DecodeEmbeddedSignedCms(byte[] signedPe)
    {
        var parsed = PeFile.Parse(signedPe);
        parsed.IsSuccess.Should().BeTrue();
        parsed.Value.HasSignature.Should().BeTrue();

        int certOffset = parsed.Value.CertTableDataOffset;
        int winCertLength = BinaryPrimitives.ReadInt32LittleEndian(signedPe.AsSpan(certOffset));
        var pkcs7 = signedPe.AsSpan(certOffset + 8, winCertLength - 8).ToArray();

        var cms = new SignedCms();
        cms.Decode(pkcs7);
        return cms;
    }

    private static byte[] ExtractDigestFromSpcIndirectData(byte[] spcContent)
    {
        var reader = new AsnReader(spcContent, AsnEncodingRules.DER);
        var outer = reader.ReadSequence();
        outer.ReadSequence(); // SpcAttributeTypeAndOptionalValue
        var digestInfo = outer.ReadSequence();
        digestInfo.ReadSequence(); // AlgorithmIdentifier
        return digestInfo.ReadOctetString();
    }

    [Fact]
    public void PeFile_should_detect_valid_pe()
    {
        var pe = CreateMinimalPe();
        PeFile.IsPeFile(pe).Should().BeTrue();
    }

    [Fact]
    public void PeFile_should_reject_non_pe()
    {
        PeFile.IsPeFile(new byte[] { 0x00, 0x01, 0x02, 0x03 }).Should().BeFalse();
        PeFile.IsPeFile(Array.Empty<byte>()).Should().BeFalse();
    }

    [Fact]
    public void PeFile_should_parse_minimal_pe()
    {
        var pe = CreateMinimalPe();
        var result = PeFile.Parse(pe);
        result.IsSuccess.Should().BeTrue();
        result.Value.IsPe32Plus.Should().BeTrue();
        result.Value.ChecksumOffset.Should().Be(88 + 64);
        result.Value.CertTableDirEntryOffset.Should().Be(88 + 112 + 4 * 8);
        result.Value.SizeOfHeaders.Should().Be(368);
        result.Value.Sections.Should().HaveCount(1);
    }

    [Fact]
    public void PeFile_should_compute_authenticode_hash()
    {
        var pe = CreateMinimalPe();
        var parsed = PeFile.Parse(pe);
        parsed.IsSuccess.Should().BeTrue();

        var hash = parsed.Value.ComputeAuthenticodeHash(pe);
        hash.Should().HaveCount(32);
        hash.Should().NotBeEquivalentTo(new byte[32]);
    }

    [Fact]
    public void AuthenticodeSigner_should_create_pkcs7_signature()
    {
        var hash = SHA256.HashData(new byte[] { 1, 2, 3, 4 });
        using var cert = CreateTestCertificate();

        var result = AuthenticodeSigner.CreateSignature(hash, cert);
        result.IsSuccess.Should().BeTrue();
        result.Value.Should().NotBeEmpty();
        result.Value[0].Should().Be(0x30);
    }

    [Fact]
    public void PeSignatureWriter_should_embed_signature_in_pe()
    {
        var pe = CreateMinimalPe();
        var fakeSignature = new byte[256];
        Random.Shared.NextBytes(fakeSignature);

        var result = PeSignatureWriter.EmbedSignature(pe, fakeSignature);
        result.IsSuccess.Should().BeTrue();

        var signed = result.Value;
        signed.Length.Should().BeGreaterThan(pe.Length);

        var parsed = PeFile.Parse(signed);
        parsed.IsSuccess.Should().BeTrue();
        parsed.Value.CertTableDataOffset.Should().Be(pe.Length);
        parsed.Value.CertTableDataSize.Should().BeGreaterThan(0);

        int certOffset = pe.Length;
        var winCertLength = BinaryPrimitives.ReadInt32LittleEndian(signed.AsSpan(certOffset));
        winCertLength.Should().Be(8 + fakeSignature.Length);
        var revision = BinaryPrimitives.ReadUInt16LittleEndian(signed.AsSpan(certOffset + 4));
        revision.Should().Be(0x0200);
        var certType = BinaryPrimitives.ReadUInt16LittleEndian(signed.AsSpan(certOffset + 6));
        certType.Should().Be(0x0002);

        var checksum = BinaryPrimitives.ReadUInt32LittleEndian(signed.AsSpan(parsed.Value.ChecksumOffset));
        checksum.Should().NotBe(0);
    }

    [Fact]
    public void PeSigner_should_sign_pe_end_to_end_with_verifiable_digest_and_signature()
    {
        var pe = CreateMinimalPe();
        using var cert = CreateTestCertificate();

        var result = PeSigner.Sign(pe, cert);
        result.IsSuccess.Should().BeTrue();

        var signed = result.Value;
        signed.Length.Should().BeGreaterThan(pe.Length);
        (signed.Length % 8).Should().Be(0);

        PeFile.IsPeFile(signed).Should().BeTrue();
        PeFile.IsSigned(signed).Should().BeTrue();

        var parsed = PeFile.Parse(signed).Value;
        (parsed.CertTableDataOffset % 8).Should().Be(0);

        var cms = DecodeEmbeddedSignedCms(signed);
        cms.CheckSignature(new X509Certificate2Collection(cert), verifySignatureOnly: true);

        var embeddedDigest = ExtractDigestFromSpcIndirectData(cms.ContentInfo.Content);
        var recomputedDigest = parsed.ComputeAuthenticodeHash(signed);
        embeddedDigest.Should().Equal(recomputedDigest);
    }

    [Fact]
    public void PeSigner_should_8_byte_align_unaligned_pe_and_preserve_matching_digest()
    {
        var unalignedPe = CreateMinimalPe(totalSize: 517);
        using var cert = CreateTestCertificate();

        var result = PeSigner.Sign(unalignedPe, cert);
        result.IsSuccess.Should().BeTrue();

        var signed = result.Value;
        var parsed = PeFile.Parse(signed).Value;

        parsed.CertTableDataOffset.Should().Be(520);
        (signed.Length % 8).Should().Be(0);

        var cms = DecodeEmbeddedSignedCms(signed);
        cms.CheckSignature(new X509Certificate2Collection(cert), verifySignatureOnly: true);

        var embeddedDigest = ExtractDigestFromSpcIndirectData(cms.ContentInfo.Content);
        var recomputedDigest = parsed.ComputeAuthenticodeHash(signed);
        embeddedDigest.Should().Equal(recomputedDigest);
    }

    [Fact]
    public void PeSigner_should_replace_existing_signature_cleanly_when_resigning()
    {
        var pe = CreateMinimalPe(totalSize: 517);
        using var firstCert = CreateTestCertificate("CN=First Signer");
        using var secondCert = CreateTestCertificate("CN=Second Signer");

        var firstSigned = PeSigner.Sign(pe, firstCert).Value;
        var firstParsed = PeFile.Parse(firstSigned).Value;

        var secondSigned = PeSigner.Sign(firstSigned, secondCert).Value;
        var secondParsed = PeFile.Parse(secondSigned).Value;

        secondParsed.CertTableDataOffset.Should().Be(firstParsed.CertTableDataOffset);

        var cms = DecodeEmbeddedSignedCms(secondSigned);
        cms.SignerInfos[0].Certificate!.Subject.Should().Be("CN=Second Signer");
        cms.CheckSignature(new X509Certificate2Collection(secondCert), verifySignatureOnly: true);

        var embeddedDigest = ExtractDigestFromSpcIndirectData(cms.ContentInfo.Content);
        var recomputedDigest = secondParsed.ComputeAuthenticodeHash(secondSigned);
        embeddedDigest.Should().Equal(recomputedDigest);
    }

    [Fact]
    public async Task PeSigner_should_embed_rfc3161_timestamp_unsigned_attribute()
    {
        var pe = CreateMinimalPe();
        using var cert = CreateTestCertificate();

        var fakeTimestampToken = new AsnWriter(AsnEncodingRules.DER);
        fakeTimestampToken.PushSequence();
        fakeTimestampToken.WriteOctetString(new byte[] { 0xDE, 0xAD, 0xBE, 0xEF });
        fakeTimestampToken.PopSequence();
        var tokenBytes = fakeTimestampToken.Encode();

        var context = new ExeSigningContext(
            cert,
            Maybe<Func<byte[], Task<Result<byte[]>>>>.From(_ => Task.FromResult(Result.Success(tokenBytes))),
            FailOnTimestampError: true);

        var result = await PeSigner.Sign(pe, context);
        result.IsSuccess.Should().BeTrue();

        var cms = DecodeEmbeddedSignedCms(result.Value);
        cms.CheckSignature(new X509Certificate2Collection(cert), verifySignatureOnly: true);

        var timestampAttr = cms.SignerInfos[0].UnsignedAttributes
            .Cast<CryptographicAttributeObject>()
            .FirstOrDefault(a => a.Oid.Value == AuthenticodeSigner.Rfc3161TimestampOid);

        timestampAttr.Should().NotBeNull();
        timestampAttr!.Values[0].RawData.Should().Equal(tokenBytes);
    }

    [Fact]
    public async Task AuthenticodeSigner_should_continue_without_timestamp_when_default_timestamp_fails()
    {
        var hash = SHA256.HashData(new byte[] { 1, 2, 3, 4 });
        using var cert = CreateTestCertificate();

        var result = await AuthenticodeSigner.CreateSignature(
            hash,
            cert,
            Maybe<Func<byte[], Task<Result<byte[]>>>>.From(_ => Task.FromResult(Result.Failure<byte[]>("TSA unreachable"))),
            failOnTimestampError: false);

        result.IsSuccess.Should().BeTrue();
        var cms = new SignedCms();
        cms.Decode(result.Value);
        cms.CheckSignature(new X509Certificate2Collection(cert), verifySignatureOnly: true);
    }

    [Fact]
    public async Task AuthenticodeSigner_should_fail_when_explicit_timestamp_fails()
    {
        var hash = SHA256.HashData(new byte[] { 1, 2, 3, 4 });
        using var cert = CreateTestCertificate();

        var result = await AuthenticodeSigner.CreateSignature(
            hash,
            cert,
            Maybe<Func<byte[], Task<Result<byte[]>>>>.From(_ => Task.FromResult(Result.Failure<byte[]>("TSA unreachable"))),
            failOnTimestampError: true);

        result.IsFailure.Should().BeTrue();
        result.Error.Should().Contain("TSA unreachable");
    }

    [Fact]
    public async Task SimpleExePacker_should_sign_installer_uninstaller_and_unsigned_pe_while_preserving_pre_signed_dll()
    {
        using var appCert = CreateTestCertificate("CN=My App Publisher");
        using var vendorCert = CreateTestCertificate("CN=Microsoft Corporation");

        var stubPe = CreateMinimalPe(totalSize: 512);
        var appExe = CreateMinimalPe(totalSize: 523);
        var preSignedVendorDll = PeSigner.Sign(CreateMinimalPe(totalSize: 512), vendorCert).Value;
        var configBytes = System.Text.Encoding.UTF8.GetBytes("{\"ok\":true}");

        var publishDir = new RootContainer(
            new INamedByteSource[]
            {
                new Resource("MyApp.exe", ByteSource.FromBytes(appExe)),
                new Resource("Microsoft.Runtime.dll", ByteSource.FromBytes(preSignedVendorDll)),
                new Resource("appsettings.json", ByteSource.FromBytes(configBytes))
            },
            Array.Empty<INamedContainer>());

        var metadata = new ExeInstallerMetadata("com.example.myapp", "My App", "1.0.0", "My App Publisher", "Desc", "MyApp.exe", false);
        var signingContext = new ExeSigningContext(appCert);

        var buildResult = await SimpleExePacker.Build(
            ByteSource.FromBytes(stubPe),
            publishDir,
            metadata,
            Maybe<IByteSource>.None,
            Maybe<ExeSigningContext>.From(signingContext));

        buildResult.IsSuccess.Should().BeTrue();

        var installerBytes = (await buildResult.Value.Installer.ReadAll()).Value;
        var installerCms = DecodeEmbeddedSignedCms(installerBytes);
        installerCms.SignerInfos[0].Certificate!.Subject.Should().Be("CN=My App Publisher");
        installerCms.CheckSignature(new X509Certificate2Collection(appCert), verifySignatureOnly: true);

        using var installerStream = new MemoryStream(installerBytes);
        var located = PayloadExtractor.TryLocateAppendedPayload(installerStream);
        located.HasValue.Should().BeTrue();

        var zipBytes = new byte[located.Value.PayloadLength];
        installerStream.Position = located.Value.PayloadStart;
        installerStream.ReadExactly(zipBytes);

        using var zipStream = new MemoryStream(zipBytes);
        using var archive = new ZipArchive(zipStream, ZipArchiveMode.Read);

        byte[] ReadEntry(string name)
        {
            using var entryStream = archive.GetEntry(name)!.Open();
            using var ms = new MemoryStream();
            entryStream.CopyTo(ms);
            return ms.ToArray();
        }

        var uninstallerBytes = ReadEntry("Support/Uninstaller.exe");
        var uninstallerCms = DecodeEmbeddedSignedCms(uninstallerBytes);
        uninstallerCms.SignerInfos[0].Certificate!.Subject.Should().Be("CN=My App Publisher");
        uninstallerCms.CheckSignature(new X509Certificate2Collection(appCert), verifySignatureOnly: true);

        var packagedAppExe = ReadEntry("Content/MyApp.exe");
        var appExeCms = DecodeEmbeddedSignedCms(packagedAppExe);
        appExeCms.SignerInfos[0].Certificate!.Subject.Should().Be("CN=My App Publisher");
        appExeCms.CheckSignature(new X509Certificate2Collection(appCert), verifySignatureOnly: true);

        var packagedVendorDll = ReadEntry("Content/Microsoft.Runtime.dll");
        packagedVendorDll.Should().Equal(preSignedVendorDll);

        var packagedConfig = ReadEntry("Content/appsettings.json");
        packagedConfig.Should().Equal(configBytes);
    }

    [Fact]
    public async Task PayloadExtractor_should_locate_payload_even_with_signature_larger_than_4kb()
    {
        var stubPe = CreateMinimalPe(totalSize: 512);
        var appExe = CreateMinimalPe(totalSize: 512);

        var publishDir = new RootContainer(
            new INamedByteSource[] { new Resource("MyApp.exe", ByteSource.FromBytes(appExe)) },
            Array.Empty<INamedContainer>());

        var metadata = new ExeInstallerMetadata("com.example.myapp", "My App", "1.0.0", "Vendor", "Desc", "MyApp.exe", false);

        var unsignedBuild = await SimpleExePacker.Build(
            ByteSource.FromBytes(stubPe),
            publishDir,
            metadata,
            Maybe<IByteSource>.None);

        unsignedBuild.IsSuccess.Should().BeTrue();
        var unsignedInstaller = (await unsignedBuild.Value.Installer.ReadAll()).Value;

        // Simulate a 12 KB Authenticode signature (certificate chain + RFC 3161 timestamp)
        var largeSignature = new byte[12 * 1024];
        Random.Shared.NextBytes(largeSignature);

        var signedInstaller = PeSignatureWriter.EmbedSignature(unsignedInstaller, largeSignature).Value;

        using var stream = new MemoryStream(signedInstaller);
        var located = PayloadExtractor.TryLocateAppendedPayload(stream);

        located.HasValue.Should().BeTrue("PayloadExtractor must locate the payload before the PE Certificate Table regardless of signature size");

        var zipBytes = new byte[located.Value.PayloadLength];
        stream.Position = located.Value.PayloadStart;
        stream.ReadExactly(zipBytes);

        using var zipStream = new MemoryStream(zipBytes);
        using var archive = new ZipArchive(zipStream, ZipArchiveMode.Read);
        archive.GetEntry("metadata.json").Should().NotBeNull();
        archive.GetEntry("Content/MyApp.exe").Should().NotBeNull();
    }

    [Fact]
    public void PeSigner_SignIfPe_should_pass_through_non_pe_data()
    {
        using var cert = CreateTestCertificate();
        var notPe = new byte[] { 0x01, 0x02, 0x03, 0x04, 0x05 };

        var result = PeSigner.SignIfPe(notPe, cert);
        result.IsSuccess.Should().BeTrue();
        result.Value.Should().BeEquivalentTo(notPe);
    }

    [Fact]
    public void PeChecksum_should_be_deterministic()
    {
        var pe = CreateMinimalPe();
        int checksumOffset = 88 + 64;

        var checksum1 = PeSignatureWriter.CalculatePeChecksum(pe, checksumOffset);
        var checksum2 = PeSignatureWriter.CalculatePeChecksum(pe, checksumOffset);

        checksum1.Should().Be(checksum2);
        checksum1.Should().NotBe(0);
    }
}
