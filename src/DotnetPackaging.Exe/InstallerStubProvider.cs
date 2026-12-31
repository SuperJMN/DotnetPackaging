using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using CSharpFunctionalExtensions;
using NuGet.Versioning;
using Serilog;
using Path = System.IO.Path;
using DotnetPackaging.Publish;
using Zafiro.DivineBytes;

namespace DotnetPackaging.Exe;

internal sealed class InstallerStubProvider(ILogger logger, IHttpClientFactory httpClientFactory, DotnetPublisher? publisher = null)
{
    internal const string DefaultStubRepository = "SuperJMN/DotnetPackaging.Exe.Installer";
    private const string LegacyStubRepository = "SuperJMN/DotnetPackaging";

    private readonly IHttpClientFactory httpClientFactory = httpClientFactory ?? throw new ArgumentNullException(nameof(httpClientFactory));
    private readonly DotnetPublisher? publisher = publisher;

    public Task<Result<IByteSource>> ResolveStub(string rid, string? versionOverride = null)
    {
        return GetStub(rid, versionOverride).Map(FileByteSource.OpenRead);
    }

    public Task<Result<string>> GetStub(string rid, string? versionOverride = null)
    {
        var overridePath = GetOverridePath();
        if (overridePath.HasValue)
        {
            return Task.FromResult(Result.Success(overridePath.Value));
        }

        var configuredBase = Environment.GetEnvironmentVariable("DOTNETPACKAGING_STUB_URL_BASE");
        if (!string.IsNullOrWhiteSpace(configuredBase))
        {
            return DetermineExplicitOrAssemblyVersion(versionOverride)
                .Bind(v => GetOrDownloadFromCustomBase(rid, v, configuredBase));
        }

        var explicitVersion = ResolveExplicitVersion(versionOverride);
        if (explicitVersion.HasValue)
        {
            return StubVersion.Parse(explicitVersion.Value)
                .Bind(v => GetOrDownloadTaggedStub(rid, v));
        }

        return IsDefaultRepository(ResolveStubRepository())
            ? PinnedStub.For(rid).Bind(stub => GetOrDownloadPinnedStub(rid, stub))
            : GetOrDownloadLatestStub(rid);
    }

    private static bool IsDefaultRepository(string repository)
    {
        return string.Equals(repository, DefaultStubRepository, StringComparison.OrdinalIgnoreCase);
    }

    private Task<Result<string>> GetOrDownloadPinnedStub(string rid, PinnedStub stub)
    {
        return DownloadSelection(rid, new ReleaseAssetSelection(
            stub.AssetName,
            stub.Url,
            Maybe<string>.None,
            stub.Sha256,
            PinnedStub.Version));
    }

    private static Maybe<string> ResolveExplicitVersion(string? versionOverride)
    {
        if (!string.IsNullOrWhiteSpace(versionOverride))
        {
            return Maybe<string>.From(versionOverride);
        }

        var fromEnv = Environment.GetEnvironmentVariable("DOTNETPACKAGING_STUB_VERSION");
        return !string.IsNullOrWhiteSpace(fromEnv)
            ? Maybe<string>.From(fromEnv)
            : Maybe<string>.None;
    }

    private static Result<StubVersion> DetermineExplicitOrAssemblyVersion(string? versionOverride)
    {
        var raw = ResolveExplicitVersion(versionOverride).GetValueOrDefault(ReadAssemblyVersion());
        return StubVersion.Parse(raw);
    }

    private static string ReadAssemblyVersion()
    {
        var asm = typeof(InstallerStubProvider).Assembly;
        var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(info))
        {
            var plus = info.IndexOf('+');
            var ver = plus > 0 ? info.Substring(0, plus) : info;
            return ver.TrimStart('v', 'V');
        }

        var version = asm.GetName().Version;
        return version is null ? "0.0.0" : new Version(version.Major, version.Minor, version.Build < 0 ? 0 : version.Build).ToString();
    }

    private static string ResolveStubRepository()
    {
        var configured = Environment.GetEnvironmentVariable("DOTNETPACKAGING_STUB_REPO");
        return string.IsNullOrWhiteSpace(configured) ? DefaultStubRepository : configured.Trim();
    }

    private Maybe<string> GetOverridePath()
    {
        var overridePath = Environment.GetEnvironmentVariable("DOTNETPACKAGING_STUB_PATH");
        return !string.IsNullOrWhiteSpace(overridePath) && File.Exists(overridePath)
            ? Maybe<string>.From(Path.GetFullPath(overridePath))
            : Maybe<string>.None;
    }

    private static string GetCacheBase()
    {
        var cacheBase = Environment.GetEnvironmentVariable("DOTNETPACKAGING_STUB_CACHE");
        return string.IsNullOrWhiteSpace(cacheBase) ? GetDefaultCacheDir() : cacheBase;
    }

    private static string GetCacheTargetPath(string rid, string versionKey)
    {
        var cacheDir = Path.Combine(GetCacheBase(), rid, SanitizeCacheSegment(versionKey));
        return Path.Combine(cacheDir, "InstallerStub.exe");
    }

    private static Maybe<string> FindAnyCachedStub(string rid)
    {
        var ridDir = Path.Combine(GetCacheBase(), rid);
        if (!Directory.Exists(ridDir))
        {
            return Maybe<string>.None;
        }

        var cached = Directory.EnumerateFiles(ridDir, "InstallerStub.exe", SearchOption.AllDirectories)
            .Select(path => new FileInfo(path))
            .OrderByDescending(info => info.LastWriteTimeUtc)
            .FirstOrDefault();

        return cached is null ? Maybe<string>.None : Maybe<string>.From(cached.FullName);
    }

    private async Task<Result<string>> GetOrDownloadFromCustomBase(string rid, StubVersion version, string configuredBase)
    {
        var targetPath = GetCacheTargetPath(rid, version.AssetVersion);
        if (File.Exists(targetPath))
        {
            return Result.Success(targetPath);
        }

        var baseUrl = configuredBase.EndsWith('/') ? configuredBase : configuredBase + "/";
        var exeUrl = baseUrl + version.LegacyAssetName(rid);
        var shaUrl = baseUrl + version.LegacyChecksumName(rid);

        return await DownloadAndVerify(exeUrl, Maybe<string>.From(shaUrl), Maybe<string>.None, version.LegacyAssetName(rid), targetPath);
    }

    private async Task<Result<string>> GetOrDownloadTaggedStub(string rid, StubVersion version)
    {
        var targetPath = GetCacheTargetPath(rid, version.AssetVersion);
        if (File.Exists(targetPath))
        {
            return Result.Success(targetPath);
        }

        var repo = ResolveStubRepository();
        foreach (var tag in version.TagCandidates())
        {
            var releaseResult = await FetchRelease(repo, $"tags/{tag}");
            if (releaseResult.IsSuccess)
            {
                var selection = SelectAssetFromRelease(releaseResult.Value, rid);
                if (selection.IsSuccess)
                {
                    return await DownloadSelection(rid, selection.Value);
                }
            }
        }

        return await GetOrDownloadLatestStub(rid);
    }

    private async Task<Result<string>> GetOrDownloadLatestStub(string rid)
    {
        var repo = ResolveStubRepository();
        var latestResult = await ResolveLatestReleaseSelection(repo, rid);

        if (latestResult.IsFailure && IsDefaultRepository(repo))
        {
            logger.Warning(
                "Could not resolve latest installer stub from {Repo} ({Error}). Falling back to legacy releases in {LegacyRepo}.",
                repo,
                latestResult.Error,
                LegacyStubRepository);
            latestResult = await ResolveLatestReleaseSelection(LegacyStubRepository, rid);
        }

        if (latestResult.IsSuccess)
        {
            return await DownloadSelection(rid, latestResult.Value);
        }

        var cachedFallback = FindAnyCachedStub(rid);
        if (cachedFallback.HasValue)
        {
            logger.Warning(
                "Unable to check latest installer stub online ({Error}). Using cached stub at {Path}.",
                latestResult.Error,
                cachedFallback.Value);
            return Result.Success(cachedFallback.Value);
        }

        return Result.Failure<string>(latestResult.Error);
    }

    private async Task<Result<string>> DownloadSelection(string rid, ReleaseAssetSelection selection)
    {
        var targetPath = GetCacheTargetPath(rid, selection.VersionKey);
        if (File.Exists(targetPath))
        {
            return Result.Success(targetPath);
        }

        logger.Information(
            "Downloading installer stub {AssetName} ({RID}, version {Version}). Cache: {CachePath}",
            selection.AssetName,
            rid,
            selection.VersionKey,
            Path.GetDirectoryName(targetPath));

        return await DownloadAndVerify(
            selection.ExeUrl,
            selection.ShaUrl,
            selection.ExpectedSha256,
            selection.AssetName,
            targetPath);
    }

    private async Task<Result<ReleaseAssetSelection>> ResolveLatestReleaseSelection(string repo, string rid)
    {
        var releaseResult = await FetchRelease(repo, "latest");
        if (releaseResult.IsFailure)
        {
            return Result.Failure<ReleaseAssetSelection>(releaseResult.Error);
        }

        return SelectAssetFromRelease(releaseResult.Value, rid);
    }

    private async Task<Result<GhRelease>> FetchRelease(string repo, string endpoint)
    {
        try
        {
            var url = $"https://api.github.com/repos/{repo}/releases/{endpoint}";
            using var client = CreateClient();
            using var resp = await client.GetAsync(url);
            if (!resp.IsSuccessStatusCode)
            {
                return Result.Failure<GhRelease>($"GitHub releases API returned HTTP {(int)resp.StatusCode} for {repo}/{endpoint}.");
            }

            var json = await resp.Content.ReadAsStringAsync();
            var release = JsonSerializer.Deserialize<GhRelease>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            return release is null
                ? Result.Failure<GhRelease>("Invalid response from GitHub releases API.")
                : Result.Success(release);
        }
        catch (Exception ex)
        {
            return Result.Failure<GhRelease>(ex.Message);
        }
    }

    internal static Result<ReleaseAssetSelection> SelectAssetFromRelease(GhRelease release, string rid)
    {
        var exeAsset = release.Assets.FirstOrDefault(a => MatchesRidExecutable(a.Name, rid));
        if (exeAsset is null)
        {
            return Result.Failure<ReleaseAssetSelection>($"Release '{release.TagName}' does not contain a stub asset for {rid}.");
        }

        var expectedSha256 = ParseSha256Digest(exeAsset.Digest);

        var expectedPrefix = Path.GetFileNameWithoutExtension(exeAsset.Name);
        var shaAsset = release.Assets.FirstOrDefault(a => a.Name.Equals(exeAsset.Name + ".sha256", StringComparison.OrdinalIgnoreCase))
                       ?? release.Assets.FirstOrDefault(a => a.Name.StartsWith(expectedPrefix, StringComparison.OrdinalIgnoreCase) && a.Name.EndsWith(".sha256", StringComparison.OrdinalIgnoreCase));

        var shaUrl = shaAsset is null ? Maybe<string>.None : Maybe<string>.From(shaAsset.BrowserDownloadUrl);
        var versionKey = !string.IsNullOrWhiteSpace(release.TagName)
            ? release.TagName.TrimStart('v', 'V')
            : ExtractAssetVersion(exeAsset.Name) ?? "latest";

        return Result.Success(new ReleaseAssetSelection(
            exeAsset.Name,
            exeAsset.BrowserDownloadUrl,
            shaUrl,
            expectedSha256,
            versionKey));
    }

    internal static bool MatchesRidExecutable(string assetName, string rid)
    {
        if (!assetName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // Legacy format: DotnetPackaging.Exe.Installer-win-x64-v10.1.39.exe
        if (assetName.Contains($"-{rid}-", StringComparison.OrdinalIgnoreCase)
            || assetName.EndsWith($"-{rid}.exe", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // DotnetDeployer windows-single-file naming: {name}-{version}-windows-{x86_64|arm64|x86}.exe
        var archTokens = rid.ToLowerInvariant() switch
        {
            "win-x64" => new[] { "-windows-x86_64.exe", "-windows-x64.exe" },
            "win-arm64" => new[] { "-windows-arm64.exe", "-windows-aarch64.exe" },
            "win-x86" => new[] { "-windows-x86.exe", "-windows-i686.exe" },
            _ => Array.Empty<string>()
        };

        return archTokens.Any(suffix => assetName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
    }

    private static Maybe<string> ParseSha256Digest(string? digest)
    {
        if (string.IsNullOrWhiteSpace(digest))
        {
            return Maybe<string>.None;
        }

        const string prefix = "sha256:";
        var value = digest.Trim();
        if (value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            value = value.Substring(prefix.Length).Trim();
        }

        return value.Length == 64 ? Maybe<string>.From(value) : Maybe<string>.None;
    }

    private async Task<Result<string>> DownloadAndVerify(
        string exeUrl,
        Maybe<string> shaUrl,
        Maybe<string> expectedSha256,
        string assetName,
        string targetPath)
    {
        try
        {
            var cacheDir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrWhiteSpace(cacheDir))
            {
                Directory.CreateDirectory(cacheDir);
            }

            using var client = CreateClient();

            var expectedHash = expectedSha256;
            if (expectedHash.HasNoValue && shaUrl.HasValue)
            {
                logger.Debug("Downloading checksum: {Url}", shaUrl.Value);
                var shaText = await client.GetStringAsync(shaUrl.Value);
                var parsed = shaText
                    .Trim()
                    .Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                    .FirstOrDefault();

                if (string.IsNullOrWhiteSpace(parsed))
                {
                    return Result.Failure<string>("Invalid .sha256 file contents");
                }

                expectedHash = Maybe<string>.From(parsed);
            }

            var tmpDir = Path.Combine(Path.GetTempPath(), "dp-stub-dl-" + Guid.NewGuid());
            Directory.CreateDirectory(tmpDir);
            var tmpPath = Path.Combine(tmpDir, assetName);

            try
            {
                logger.Debug("Downloading stub: {Url}", exeUrl);
                using (var resp = await client.GetAsync(exeUrl, HttpCompletionOption.ResponseHeadersRead))
                {
                    if (!resp.IsSuccessStatusCode)
                    {
                        return Result.Failure<string>($"Failed to download stub: {exeUrl} (HTTP {(int)resp.StatusCode})");
                    }

                    await using var stream = await resp.Content.ReadAsStreamAsync();
                    await using var outFs = File.Create(tmpPath);
                    await stream.CopyToAsync(outFs);
                }

                if (expectedHash.HasValue)
                {
                    await using var fs = File.OpenRead(tmpPath);
                    using var sha = SHA256.Create();
                    var hash = await sha.ComputeHashAsync(fs);
                    var actual = Convert.ToHexString(hash);
                    if (!string.Equals(actual, expectedHash.Value, StringComparison.OrdinalIgnoreCase))
                    {
                        return Result.Failure<string>($"Checksum mismatch for stub. Expected {expectedHash.Value}, got {actual}");
                    }
                }

                File.Move(tmpPath, targetPath, overwrite: true);
                return Result.Success(targetPath);
            }
            finally
            {
                TryDelete(tmpDir);
            }
        }
        catch (Exception ex)
        {
            return Result.Failure<string>(ex.Message);
        }
    }

    private static string GetDefaultCacheDir()
    {
        var baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(baseDir)) baseDir = Path.GetTempPath();
        return Path.Combine(baseDir, "DotnetPackaging", "stubs");
    }

    private static string SanitizeCacheSegment(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(value.Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray()).Trim();
        return string.IsNullOrWhiteSpace(cleaned) ? "latest" : cleaned;
    }

    private static string? ExtractAssetVersion(string assetName)
    {
        var nameWithoutExt = Path.GetFileNameWithoutExtension(assetName);
        var versionMarker = nameWithoutExt.LastIndexOf("-v", StringComparison.OrdinalIgnoreCase);
        if (versionMarker < 0)
        {
            return null;
        }

        var start = versionMarker + 2;
        return start >= nameWithoutExt.Length ? null : nameWithoutExt.Substring(start);
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, true);
            }
        }
        catch
        {
        }
    }

    internal sealed record ReleaseAssetSelection(
        string AssetName,
        string ExeUrl,
        Maybe<string> ShaUrl,
        Maybe<string> ExpectedSha256,
        string VersionKey);

    private sealed record StubVersion(string AssetVersion, string ReleaseTag)
    {
        public static Result<StubVersion> Parse(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return Result.Failure<StubVersion>("Unable to determine stub version.");
            }

            var trimmed = raw.Trim().TrimStart('v', 'V');
            if (!NuGetVersion.TryParse(trimmed, out var nugetVersion))
            {
                return Result.Failure<StubVersion>($"Invalid stub version '{raw}'.");
            }

            var assetVersion = nugetVersion.Version.ToString();
            var releaseTag = nugetVersion.ToNormalizedString();
            return Result.Success(new StubVersion(assetVersion, releaseTag));
        }

        public string LegacyAssetName(string rid) => $"DotnetPackaging.Exe.Installer-{rid}-v{AssetVersion}.exe";

        public string LegacyChecksumName(string rid) => LegacyAssetName(rid) + ".sha256";

        public IEnumerable<string> TagCandidates()
        {
            var tags = new List<string> { $"v{ReleaseTag}", ReleaseTag };
            if (!string.Equals(ReleaseTag, AssetVersion, StringComparison.OrdinalIgnoreCase))
            {
                tags.Add($"v{AssetVersion}");
            }

            tags.AddRange(Enumerable.Range(1, 5).Select(i => $"v{AssetVersion}-{i}"));
            return tags.Distinct(StringComparer.OrdinalIgnoreCase);
        }
    }

    internal sealed class GhRelease
    {
        [JsonPropertyName("tag_name")] public string TagName { get; set; } = string.Empty;
        [JsonPropertyName("assets")] public List<GhAsset> Assets { get; set; } = new();
    }

    private HttpClient CreateClient()
    {
        var client = httpClientFactory.CreateClient("DotnetPackaging.Tool");
        if (!client.DefaultRequestHeaders.UserAgent.Any())
        {
            client.DefaultRequestHeaders.UserAgent.ParseAdd("DotnetPackaging.Tool");
        }
        return client;
    }

    internal sealed class GhAsset
    {
        [JsonPropertyName("name")] public string Name { get; set; } = string.Empty;
        [JsonPropertyName("browser_download_url")] public string BrowserDownloadUrl { get; set; } = string.Empty;
        [JsonPropertyName("digest")] public string? Digest { get; set; }
    }
}
