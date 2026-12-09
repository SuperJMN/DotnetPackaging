using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using CSharpFunctionalExtensions;

namespace DotnetPackaging.Exe.Signing;

internal static class Rfc3161Timestamper
{
    public const string DefaultTimestampUrl = "http://timestamp.digicert.com";
    private const string TimestampQueryContentType = "application/timestamp-query";

    public static async Task<Result<byte[]>> RequestTimestamp(
        byte[] signatureBytes,
        string timestampUrl,
        HttpClient httpClient,
        CancellationToken cancellationToken = default)
    {
        if (signatureBytes == null || signatureBytes.Length == 0)
        {
            return Result.Failure<byte[]>("Signature bytes cannot be empty when requesting a timestamp.");
        }

        if (string.IsNullOrWhiteSpace(timestampUrl))
        {
            return Result.Failure<byte[]>("Timestamp server URL cannot be empty.");
        }

        return await Result.Try(async () =>
        {
            var nonce = RandomNumberGenerator.GetBytes(8);
            var request = Rfc3161TimestampRequest.CreateFromData(
                signatureBytes,
                HashAlgorithmName.SHA256,
                nonce: nonce,
                requestSignerCertificates: true);

            using var content = new ByteArrayContent(request.Encode());
            content.Headers.ContentType = new MediaTypeHeaderValue(TimestampQueryContentType);

            using var response = await httpClient.PostAsync(timestampUrl, content, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new InvalidOperationException($"Timestamp server '{timestampUrl}' returned HTTP {(int)response.StatusCode} ({response.ReasonPhrase}).");
            }

            var responseBytes = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            var token = request.ProcessResponse(responseBytes, out _);
            return token.AsSignedCms().Encode();
        }, ex => ex.Message);
    }
}
