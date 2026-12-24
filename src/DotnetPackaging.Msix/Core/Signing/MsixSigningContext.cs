using System.Security.Cryptography.X509Certificates;
using CSharpFunctionalExtensions;
using DotnetPackaging.Signing;

namespace DotnetPackaging.Msix.Core.Signing;

internal sealed record MsixSigningContext(X509Certificate2 Certificate, TimestampSettings Timestamp)
{
    private static readonly HttpClient TimestampClient = new();

    public Maybe<Func<byte[], Task<Result<byte[]>>>> TimestampProvider =>
        Timestamp.Url.Map(url => (Func<byte[], Task<Result<byte[]>>>)(signature =>
            Rfc3161Timestamper.RequestTimestamp(signature, url, TimestampClient)));
}
