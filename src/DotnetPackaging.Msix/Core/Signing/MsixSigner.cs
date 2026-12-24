using System.Formats.Asn1;
using CSharpFunctionalExtensions;
using DotnetPackaging.Signing;

namespace DotnetPackaging.Msix.Core.Signing;

/// <summary>
/// Generates AppxSignature.p7x using pure managed PKCS#7 signing: an Authenticode signature
/// over the <see cref="MsixDigests"/> of the package.
/// </summary>
internal static class MsixSigner
{
    private const string SpcSipInfoOid = "1.3.6.1.4.1.311.2.1.30";
    private const string Sha256Oid = "2.16.840.1.101.3.4.2.1";

    // Identifies the Windows component (SIP) that verifies the signatures of MSIX packages
    private const int AppxSipVersion = 0x01010000;
    private static readonly Guid AppxSipGuid = new("0AC5DF4B-CE07-4DE2-B76E-23C839A09FD1");

    public static Task<Result<byte[]>> Sign(MsixDigests digests, MsixSigningContext context, Maybe<ILogger> logger)
    {
        return AuthenticodeCms.Sign(
                BuildSpcIndirectDataContent(digests.ToBytes()),
                context.Certificate,
                context.TimestampProvider,
                context.Timestamp.FailOnError,
                logger.GetValueOrDefault())
            .Map(byte[] (pkcs7) => [.."PKCX"u8, ..pkcs7]);
    }

    private static byte[] BuildSpcIndirectDataContent(byte[] digest)
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            // SpcAttributeTypeAndOptionalValue
            using (writer.PushSequence())
            {
                writer.WriteObjectIdentifier(SpcSipInfoOid);

                // SpcSipInfo: version, SIP and five reserved numbers
                using (writer.PushSequence())
                {
                    writer.WriteInteger(AppxSipVersion);
                    writer.WriteOctetString(AppxSipGuid.ToByteArray());
                    for (var reserved = 0; reserved < 5; reserved++)
                    {
                        writer.WriteInteger(0);
                    }
                }
            }

            // DigestInfo
            using (writer.PushSequence())
            {
                using (writer.PushSequence())
                {
                    writer.WriteObjectIdentifier(Sha256Oid);
                    writer.WriteNull();
                }

                writer.WriteOctetString(digest);
            }
        }

        return writer.Encode();
    }
}
