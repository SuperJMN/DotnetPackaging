using System.Security.Cryptography.X509Certificates;
using CSharpFunctionalExtensions;
using DotnetPackaging;
using DotnetPackaging.Exe.Metadata;
using DotnetPackaging.Exe.Signing;
using DotnetPackaging.Publish;
using DotnetPackaging.Signing;
using Serilog;
using System.Net.Http;
using Zafiro.DivineBytes;

namespace DotnetPackaging.Exe;

/// <summary>
/// Windows EXE packager.
/// </summary>
public sealed class ExePackager
{
    private readonly DotnetPublisher publisher;
    private readonly ILogger logger;
    private readonly IHttpClientFactory httpClientFactory;

    public ExePackager(DotnetPublisher? publisher = null, ILogger? logger = null, IHttpClientFactory? httpClientFactory = null)
    {
        this.logger = logger ?? Log.Logger;
        this.publisher = publisher ?? new DotnetPublisher(Maybe<ILogger>.From(this.logger));
        this.httpClientFactory = httpClientFactory ?? new SimpleHttpClientFactory();
    }

    /// <summary>
    /// Creates an EXE installer from a container and metadata.
    /// </summary>
    public async Task<Result<IByteSource>> Pack(IContainer container, ExePackagerMetadata metadata)
    {
        if (container == null)
        {
            throw new ArgumentNullException(nameof(container));
        }

        if (metadata == null)
        {
            throw new ArgumentNullException(nameof(metadata));
        }

        var certificateResult = ResolveCertificate(metadata);
        if (certificateResult.IsFailure)
        {
            return Result.Failure<IByteSource>(certificateResult.Error);
        }

        var certificate = certificateResult.Value;
        using var disposableCertificate = certificate.HasValue ? certificate.Value : null;

        if (certificate.HasNoValue)
        {
            logger.Warning(
                "⚠ No code signing certificate provided (--pfx). " +
                "The resulting installer and application will be unsigned. " +
                "Windows SmartScreen will likely block execution and show security warnings to users. " +
                "For production distribution, provide a code signing certificate (--pfx <path>).");
        }

        var rid = metadata.RuntimeIdentifier.GetValueOrDefault("win-x64");
        return await GetRid(rid).Bind(async validRid =>
        {
            var signingContext = BuildSigningContext(certificate, metadata);

            var outputName = metadata.OutputName.GetValueOrDefault("setup.exe");
            var options = metadata.Options;
            var vendor = metadata.Vendor.Match(value => value, () => (string?)null);
            var stub = metadata.Stub.Match(value => value, () => (IByteSource?)null);
            var setupLogo = metadata.SetupLogo.Match(value => value, () => (IByteSource?)null);

            var stubProvider = new InstallerStubProvider(logger, httpClientFactory, publisher);
            var exeService = new ExePackagingService(publisher, stubProvider, logger);

            var result = await exeService.BuildFromDirectory(
                container,
                outputName,
                options,
                vendor,
                validRid,
                stub,
                setupLogo,
                metadata.ProjectName,
                metadata.ApplicationInfo,
                metadata.ProjectFile,
                signingContext);

            return result.Map(package => (IByteSource)package);
        });
    }

    private Maybe<ExeSigningContext> BuildSigningContext(Maybe<X509Certificate2> certificate, ExePackagerMetadata metadata)
    {
        if (certificate.HasNoValue)
        {
            return Maybe<ExeSigningContext>.None;
        }

        var (timestampUrl, failOnError) = ResolveTimestampSettings(metadata);
        Maybe<Func<byte[], Task<Result<byte[]>>>> timestampProvider = Maybe<Func<byte[], Task<Result<byte[]>>>>.None;

        if (timestampUrl.HasValue)
        {
            var url = timestampUrl.Value;
            var client = httpClientFactory.CreateClient("timestamp");
            timestampProvider = Maybe<Func<byte[], Task<Result<byte[]>>>>.From(
                signatureBytes => Rfc3161Timestamper.RequestTimestamp(signatureBytes, url, client));
        }

        return Maybe<ExeSigningContext>.From(
            new ExeSigningContext(certificate.Value, timestampProvider, failOnError, logger));
    }

    private static (Maybe<string> Url, bool FailOnError) ResolveTimestampSettings(ExePackagerMetadata metadata)
    {
        if (!metadata.EnableTimestamp)
        {
            return (Maybe<string>.None, false);
        }

        if (metadata.TimestampUrl.HasValue)
        {
            var configured = metadata.TimestampUrl.Value.Trim();
            if (string.IsNullOrEmpty(configured)
                || string.Equals(configured, "none", StringComparison.OrdinalIgnoreCase)
                || string.Equals(configured, "false", StringComparison.OrdinalIgnoreCase))
            {
                return (Maybe<string>.None, false);
            }

            return (Maybe<string>.From(configured), true);
        }

        return (Maybe<string>.From(Rfc3161Timestamper.DefaultTimestampUrl), false);
    }

    private Result<Maybe<X509Certificate2>> ResolveCertificate(ExePackagerMetadata metadata)
    {
        if (metadata.PfxPath.HasNoValue)
            return Result.Success(Maybe<X509Certificate2>.None);

        return CertificateProvider.LoadFromPfx(
                metadata.PfxPath.Value,
                metadata.PfxPassword.GetValueOrDefault(string.Empty))
            .Map(cert => Maybe<X509Certificate2>.From(cert));
    }

    private static Result<string> GetRid(string rid)
    {
        var valid = new[] { "win-x64", "win-arm64", "win-x86" };
        return valid.Contains(rid, StringComparer.OrdinalIgnoreCase)
            ? Result.Success(rid)
            : Result.Failure<string>($"Invalid Windows RID: {rid}. Use win-x64, win-arm64, or win-x86.");
    }

    private class SimpleHttpClientFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new HttpClient();
    }
}

/// <summary>
/// Options for EXE installer packaging.
/// </summary>
internal class ExeOptions
{
    public string? Name { get; set; }
    public string? Version { get; set; }
    public string? Comment { get; set; }
    public string? Id { get; set; }
    public string? Vendor { get; set; }
    public IByteSource? Stub { get; set; }
    public IByteSource? SetupLogo { get; set; }
    public Maybe<DotnetProjectKit.ApplicationInfo> ApplicationInfo { get; set; } = Maybe<DotnetProjectKit.ApplicationInfo>.None;
}
