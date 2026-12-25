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
    /// Whether to fail when the Microsoft Store would reject the package because of its manifest, its images or
    /// a missing executable.
    /// </summary>
    public bool ForStore { get; init; }

    /// <summary>
    /// Creates an MSIX package from a container with full Store-ready options.
    /// </summary>
    /// <param name="container">Source container with application files.</param>
    /// <param name="metadata">Optional metadata to generate AppxManifest.xml. It has no effect when the container has its own.</param>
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
        return Msix.Create(container, metadata, sourceIcon, log)
            .Bind(msix => ForStore ? msix.EnsureReadyForStore() : msix)
            .Bind(msix => ResolveSigning(signingOptions, msix.Publisher)
                .Bind(signing => msix.Pack(signing, log)));
    }

    private static Result<Maybe<MsixSigningContext>> ResolveSigning(
        Maybe<SigningOptions> signingOptions,
        Maybe<string> manifestPublisher)
    {
        if (!signingOptions.HasValue)
            return Result.Success(Maybe<MsixSigningContext>.None);

        var opts = signingOptions.Value;
        return manifestPublisher
            .ToResult("The manifest names no publisher, and Windows only installs a signed package that names the subject of its certificate.")
            .Bind(publisher => CertificateProvider
                .Get(opts.PfxPath, opts.PfxPassword, opts.PublisherCN ?? publisher)
                .Bind(certificate => EnsurePublisherMatches(certificate, publisher)))
            .Map(certificate => Maybe.From(new MsixSigningContext(certificate, TimestampFor(opts))));
    }

    /// <summary>
    /// Windows only installs a signed package when the manifest names the subject of the certificate as its publisher.
    /// </summary>
    private static Result<X509Certificate2> EnsurePublisherMatches(X509Certificate2 certificate, string publisher)
    {
        return Result.Try(() => new X500DistinguishedName(publisher), exception => $"The publisher '{publisher}' is not a valid distinguished name: {exception.Message}")
            .Ensure(
                name => name.Name == certificate.Subject,
                $"The publisher of the manifest, '{publisher}', must be the subject of the signing certificate, '{certificate.Subject}'.")
            .Map(_ => certificate);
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
