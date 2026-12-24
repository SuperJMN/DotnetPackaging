using System.Security.Cryptography.X509Certificates;
using CSharpFunctionalExtensions;
using DotnetPackaging.Msix.Core.Manifest;
using DotnetPackaging.Msix.Core.Signing;
using DotnetPackaging.Signing;
using Serilog;
using Zafiro.DivineBytes;

namespace DotnetPackaging.Msix;

/// <summary>
/// MSIX packager that produces Store-ready packages with optional signing and visual asset generation.
/// </summary>
public sealed class MsixPackager
{
    /// <summary>
    /// Creates an MSIX package from a container with full Store-ready options.
    /// </summary>
    /// <param name="container">Source container with application files.</param>
    /// <param name="metadata">Optional manifest metadata. If provided, AppxManifest.xml is generated.</param>
    /// <param name="signingOptions">Optional signing configuration.</param>
    /// <param name="sourceIcon">Optional source icon bytes for visual asset generation.</param>
    /// <param name="logger">Optional logger.</param>
    public Task<Result<IByteSource>> Pack(
        IContainer container,
        Maybe<AppManifestMetadata> metadata,
        Maybe<SigningOptions> signingOptions = default,
        Maybe<byte[]> sourceIcon = default,
        ILogger? logger = null)
    {
        if (container == null)
            throw new ArgumentNullException(nameof(container));

        var log = Maybe<ILogger>.From(logger);
        var signingResult = ResolveSigning(signingOptions, metadata);

        if (signingResult.IsFailure)
            return Task.FromResult(Result.Failure<IByteSource>(signingResult.Error));

        var signing = signingResult.Value;

        var result = metadata.HasValue
            ? Msix.FromDirectoryAndMetadata(container, metadata.Value, sourceIcon, signing, log)
            : Msix.FromDirectory(container, signing, log);

        return Task.FromResult(result);
    }

    private static Result<Maybe<MsixSigningContext>> ResolveSigning(
        Maybe<SigningOptions> signingOptions,
        Maybe<AppManifestMetadata> metadata)
    {
        if (!signingOptions.HasValue)
            return Result.Success(Maybe<MsixSigningContext>.None);

        var opts = signingOptions.Value;
        return CertificateProvider
            .Get(opts.PfxPath, opts.PfxPassword, opts.PublisherCN ?? metadata.Map(m => m.Publisher).GetValueOrDefault("CN=Publisher"))
            .Bind(certificate => EnsurePublisherMatches(certificate, metadata))
            .Map(certificate => Maybe.From(new MsixSigningContext(certificate, TimestampFor(opts))));
    }

    /// <summary>
    /// Windows only installs a signed package when the manifest names the subject of the certificate as its publisher.
    /// </summary>
    private static Result<X509Certificate2> EnsurePublisherMatches(X509Certificate2 certificate, Maybe<AppManifestMetadata> metadata)
    {
        return metadata.Match(
            manifest => Result.Try(() => new X500DistinguishedName(manifest.Publisher), exception => $"The publisher '{manifest.Publisher}' is not a valid distinguished name: {exception.Message}")
                .Ensure(
                    publisher => publisher.Name == certificate.Subject,
                    $"The publisher of the manifest, '{manifest.Publisher}', must be the subject of the signing certificate, '{certificate.Subject}'.")
                .Map(_ => certificate),
            () => certificate);
    }

    // A generated certificate is only for tests, so its signature does not have to outlive it
    private static TimestampSettings TimestampFor(SigningOptions options)
    {
        return options.PfxPath.HasValue
            ? TimestampSettings.Create(options.EnableTimestamp, options.TimestampUrl)
            : TimestampSettings.Disabled;
    }
}

/// <summary>
/// Options for signing an MSIX package.
/// </summary>
public class SigningOptions
{
    /// <summary>Optional path to a PFX certificate file. If omitted, a self-signed certificate is generated.</summary>
    public Maybe<string> PfxPath { get; set; }

    /// <summary>Password for the PFX file.</summary>
    public Maybe<string> PfxPassword { get; set; }

    /// <summary>Publisher CN for self-signed certificate generation. Falls back to the manifest Publisher if not set.</summary>
    public string? PublisherCN { get; set; }

    /// <summary>
    /// RFC 3161 server that timestamps signatures made with <see cref="PfxPath"/>, so that the package still installs
    /// once the certificate expires. If omitted, a default server is used and failing to reach it is only a warning.
    /// </summary>
    public Maybe<string> TimestampUrl { get; set; }

    /// <summary>Whether signatures made with <see cref="PfxPath"/> are timestamped.</summary>
    public bool EnableTimestamp { get; set; } = true;
}
