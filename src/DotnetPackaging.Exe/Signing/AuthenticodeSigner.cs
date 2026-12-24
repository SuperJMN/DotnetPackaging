using System.Formats.Asn1;
using System.Security.Cryptography.X509Certificates;
using CSharpFunctionalExtensions;
using DotnetPackaging.Signing;
using Serilog;

namespace DotnetPackaging.Exe.Signing;

internal static class AuthenticodeSigner
{
    private const string SpcPeImageDataOid = "1.3.6.1.4.1.311.2.1.15";
    private const string Sha256Oid = "2.16.840.1.101.3.4.2.1";

    public static Result<byte[]> CreateSignature(byte[] authenticodeHash, X509Certificate2 certificate)
    {
        return AuthenticodeCms.Sign(BuildSpcIndirectDataContent(authenticodeHash), certificate);
    }

    public static Task<Result<byte[]>> CreateSignature(
        byte[] authenticodeHash,
        X509Certificate2 certificate,
        Maybe<Func<byte[], Task<Result<byte[]>>>> timestampProvider,
        bool failOnTimestampError = false,
        ILogger? logger = null)
    {
        return AuthenticodeCms.Sign(
            BuildSpcIndirectDataContent(authenticodeHash),
            certificate,
            timestampProvider,
            failOnTimestampError,
            logger);
    }

    private static byte[] BuildSpcIndirectDataContent(byte[] hash)
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        writer.PushSequence();

        // SpcAttributeTypeAndOptionalValue
        writer.PushSequence();
        writer.WriteObjectIdentifier(SpcPeImageDataOid);

        // SpcPeImageData
        writer.PushSequence();
        // flags: BIT STRING with includeResources bit set
        writer.WriteBitString(new byte[] { 0x80 }, 6);
        // file: [0] EXPLICIT SpcLink
        var ctxExplicit0 = new Asn1Tag(TagClass.ContextSpecific, 0, true);
        writer.PushSequence(ctxExplicit0);
        // SpcLink choice [2] EXPLICIT = file
        var ctxExplicit2 = new Asn1Tag(TagClass.ContextSpecific, 2, true);
        writer.PushSequence(ctxExplicit2);
        // SpcString choice [0] IMPLICIT BMPString (empty)
        writer.WriteEncodedValue(new byte[] { 0x80, 0x00 });
        writer.PopSequence(ctxExplicit2);
        writer.PopSequence(ctxExplicit0);
        writer.PopSequence(); // SpcPeImageData

        writer.PopSequence(); // SpcAttributeTypeAndOptionalValue

        // DigestInfo
        writer.PushSequence();
        writer.PushSequence();
        writer.WriteObjectIdentifier(Sha256Oid);
        writer.WriteNull();
        writer.PopSequence();
        writer.WriteOctetString(hash);
        writer.PopSequence();

        writer.PopSequence();
        return writer.Encode();
    }
}
