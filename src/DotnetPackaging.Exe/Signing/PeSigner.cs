using System.Security.Cryptography.X509Certificates;
using CSharpFunctionalExtensions;

namespace DotnetPackaging.Exe.Signing;

internal static class PeSigner
{
    public static Result<byte[]> Sign(byte[] peBytes, X509Certificate2 certificate)
    {
        return PeSignatureWriter.PrepareForSigning(peBytes)
            .Bind(prepared => PeFile.Parse(prepared)
                .Map(pe => pe.ComputeAuthenticodeHash(prepared))
                .Bind(hash => AuthenticodeSigner.CreateSignature(hash, certificate))
                .Bind(signature => PeSignatureWriter.EmbedSignature(prepared, signature)));
    }

    public static Task<Result<byte[]>> Sign(byte[] peBytes, ExeSigningContext context)
    {
        var preparedResult = PeSignatureWriter.PrepareForSigning(peBytes);
        if (preparedResult.IsFailure)
        {
            return Task.FromResult(Result.Failure<byte[]>(preparedResult.Error));
        }

        var prepared = preparedResult.Value;
        var hashResult = PeFile.Parse(prepared).Map(pe => pe.ComputeAuthenticodeHash(prepared));
        if (hashResult.IsFailure)
        {
            return Task.FromResult(Result.Failure<byte[]>(hashResult.Error));
        }

        return AuthenticodeSigner.CreateSignature(
                hashResult.Value,
                context.Certificate,
                context.TimestampProvider,
                context.FailOnTimestampError,
                context.Logger)
            .Bind(signature => PeSignatureWriter.EmbedSignature(prepared, signature));
    }

    public static Result<byte[]> SignIfPe(byte[] data, X509Certificate2 certificate)
    {
        return PeFile.IsPeFile(data)
            ? Sign(data, certificate)
            : Result.Success(data);
    }

    public static Task<Result<byte[]>> SignIfPe(byte[] data, ExeSigningContext context)
    {
        return PeFile.IsPeFile(data)
            ? Sign(data, context)
            : Task.FromResult(Result.Success(data));
    }

    public static Task<Result<byte[]>> SignIfUnsignedPe(byte[] data, ExeSigningContext context)
    {
        if (!PeFile.IsPeFile(data) || PeFile.IsSigned(data))
        {
            return Task.FromResult(Result.Success(data));
        }

        return Sign(data, context);
    }
}
