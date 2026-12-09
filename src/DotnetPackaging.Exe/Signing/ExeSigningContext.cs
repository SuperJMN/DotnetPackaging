using System.Security.Cryptography.X509Certificates;
using CSharpFunctionalExtensions;
using Serilog;

namespace DotnetPackaging.Exe.Signing;

internal sealed record ExeSigningContext(
    X509Certificate2 Certificate,
    Maybe<Func<byte[], Task<Result<byte[]>>>> TimestampProvider = default,
    bool FailOnTimestampError = false,
    ILogger? Logger = null);
