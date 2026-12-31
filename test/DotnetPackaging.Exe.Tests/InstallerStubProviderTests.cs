using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using CSharpFunctionalExtensions;
using DotnetPackaging.Exe;
using FluentAssertions;
using Serilog;
using Xunit;

namespace DotnetPackaging.Exe.Tests;

public class InstallerStubProviderTests
{
    private const string CustomRepository = "example/stubs";

    [Theory]
    [InlineData("win-x64", "x86_64")]
    [InlineData("win-arm64", "arm64")]
    public async Task Default_stub_is_the_pinned_release_and_its_contents_are_verified(string rid, string architecture)
    {
        var url = $"https://github.com/SuperJMN/DotnetPackaging.Exe.Installer/releases/download/v{PinnedStub.Version}/"
                  + $"dotnetpackaging.exe.installer-{PinnedStub.Version}-windows-{architecture}.exe";
        var handler = new StubHttpMessageHandler();
        handler.Register(url, () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) });

        var result = await GetDefaultStub(handler, rid, Path.Combine(Path.GetTempPath(), "dp-stub-provider-" + Guid.NewGuid()));

        result.IsFailure.Should().BeTrue();
        result.Error.Should().Contain("Checksum mismatch");
        handler.Requests.Should().Equal(url);
    }

    [Fact]
    public async Task Downloaded_pinned_stub_is_used_without_connection()
    {
        var cacheDir = Path.Combine(Path.GetTempPath(), "dp-stub-provider-" + Guid.NewGuid());
        var cachedPath = Path.Combine(cacheDir, "win-x64", PinnedStub.Version, "InstallerStub.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(cachedPath)!);
        await File.WriteAllBytesAsync(cachedPath, [1, 2, 3]);
        var handler = new StubHttpMessageHandler();

        var result = await GetDefaultStub(handler, "win-x64", cacheDir);

        result.IsSuccess.Should().BeTrue(result.IsFailure ? result.Error : string.Empty);
        result.Value.Should().Be(cachedPath);
        handler.Requests.Should().BeEmpty();
        Directory.Delete(cacheDir, true);
    }

    private static async Task<Result<string>> GetDefaultStub(HttpMessageHandler handler, string rid, string cacheDir)
    {
        using var environment = new EnvironmentOverride()
            .Set("DOTNETPACKAGING_STUB_URL_BASE", null)
            .Set("DOTNETPACKAGING_STUB_VERSION", null)
            .Set("DOTNETPACKAGING_STUB_PATH", null)
            .Set("DOTNETPACKAGING_STUB_REPO", null)
            .Set("DOTNETPACKAGING_STUB_CACHE", cacheDir);

        return await new InstallerStubProvider(new LoggerConfiguration().CreateLogger(), new FakeHttpClientFactory(handler)).GetStub(rid);
    }

    [Fact]
    public async Task Uses_major_minor_patch_version_when_requesting_stub_assets()
    {
        var rid = "win-x64";
        var cacheDir = Path.Combine(Path.GetTempPath(), "dp-stub-provider-" + Guid.NewGuid());
        var baseUrl = "https://example.com/releases/";
        var version = "8.0.75-1+abc";
        var exeBytes = new byte[] { 1, 2, 3, 4 };
        var expectedHash = Convert.ToHexString(SHA256.HashData(exeBytes));

        var handler = new StubHttpMessageHandler();
        var factory = new FakeHttpClientFactory(handler);
        var logger = new LoggerConfiguration().CreateLogger();
        var provider = new InstallerStubProvider(logger, factory);

        var shaUrl = baseUrl + $"DotnetPackaging.Exe.Installer-{rid}-v8.0.75.0.exe.sha256";
        var exeUrl = baseUrl + $"DotnetPackaging.Exe.Installer-{rid}-v8.0.75.0.exe";

        handler.Register(shaUrl, () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(expectedHash) });
        handler.Register(exeUrl, () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(exeBytes) });

        using (new EnvironmentOverride()
                   .Set("DOTNETPACKAGING_STUB_URL_BASE", baseUrl)
                   .Set("DOTNETPACKAGING_STUB_CACHE", cacheDir))
        {
            var result = await provider.GetStub(rid, version);

            result.IsSuccess.Should().BeTrue(result.IsFailure ? result.Error : string.Empty);
            File.Exists(result.Value).Should().BeTrue();
            File.ReadAllBytes(result.Value).Should().BeEquivalentTo(exeBytes);

            handler.Requests.Should().Contain(shaUrl);
            handler.Requests.Should().Contain(exeUrl);
        }

        try { if (Directory.Exists(cacheDir)) Directory.Delete(cacheDir, true); } catch { }
    }

    [Fact]
    public async Task Downloads_latest_stub_from_custom_repo_and_verifies_github_sha256_digest()
    {
        var rid = "win-x64";
        var cacheDir = Path.Combine(Path.GetTempPath(), "dp-stub-provider-" + Guid.NewGuid());
        var exeBytes = new byte[] { 0x4D, 0x5A, 0x90, 0x00, 0x42 };
        var shaHex = Convert.ToHexString(SHA256.HashData(exeBytes)).ToLowerInvariant();
        var assetUrl = "https://example.com/downloads/dotnetpackaging.exe.installer-1.0.0-windows-x86_64.exe";
        var releaseUrl = $"https://api.github.com/repos/{CustomRepository}/releases/latest";

        var releasePayload = JsonSerializer.Serialize(new
        {
            tag_name = "v1.0.0",
            assets = new[]
            {
                new
                {
                    name = "dotnetpackaging.exe.installer-1.0.0-windows-x86_64.exe",
                    browser_download_url = assetUrl,
                    digest = $"sha256:{shaHex}"
                },
                new
                {
                    name = "dotnetpackaging.exe.installer-1.0.0-windows-arm64.exe",
                    browser_download_url = "https://example.com/downloads/dotnetpackaging.exe.installer-1.0.0-windows-arm64.exe",
                    digest = $"sha256:{shaHex}"
                }
            }
        });

        var handler = new StubHttpMessageHandler();
        handler.Register(releaseUrl, () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(releasePayload) });
        handler.Register(assetUrl, () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(exeBytes) });

        var provider = new InstallerStubProvider(new LoggerConfiguration().CreateLogger(), new FakeHttpClientFactory(handler));

        using (new EnvironmentOverride()
                   .Set("DOTNETPACKAGING_STUB_URL_BASE", null)
                   .Set("DOTNETPACKAGING_STUB_VERSION", null)
                   .Set("DOTNETPACKAGING_STUB_PATH", null)
                   .Set("DOTNETPACKAGING_STUB_REPO", CustomRepository)
                   .Set("DOTNETPACKAGING_STUB_CACHE", cacheDir))
        {
            var first = await provider.GetStub(rid);
            first.IsSuccess.Should().BeTrue(first.IsFailure ? first.Error : string.Empty);
            File.ReadAllBytes(first.Value).Should().Equal(exeBytes);

            // Second call should reuse cache without downloading the binary again
            var second = await provider.GetStub(rid);
            second.IsSuccess.Should().BeTrue();
            second.Value.Should().Be(first.Value);
            handler.Requests.Count(r => r == assetUrl).Should().Be(1);
        }

        try { if (Directory.Exists(cacheDir)) Directory.Delete(cacheDir, true); } catch { }
    }

    [Fact]
    public async Task Rejects_stub_when_github_digest_does_not_match()
    {
        var rid = "win-arm64";
        var cacheDir = Path.Combine(Path.GetTempPath(), "dp-stub-provider-" + Guid.NewGuid());
        var exeBytes = new byte[] { 0x4D, 0x5A, 0x01, 0x02 };
        var wrongDigest = new string('0', 64);
        var assetUrl = "https://example.com/downloads/dotnetpackaging.exe.installer-1.0.0-windows-arm64.exe";
        var releaseUrl = $"https://api.github.com/repos/{CustomRepository}/releases/latest";

        var releasePayload = JsonSerializer.Serialize(new
        {
            tag_name = "v1.0.0",
            assets = new[]
            {
                new
                {
                    name = "dotnetpackaging.exe.installer-1.0.0-windows-arm64.exe",
                    browser_download_url = assetUrl,
                    digest = $"sha256:{wrongDigest}"
                }
            }
        });

        var handler = new StubHttpMessageHandler();
        handler.Register(releaseUrl, () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(releasePayload) });
        handler.Register(assetUrl, () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(exeBytes) });

        var provider = new InstallerStubProvider(new LoggerConfiguration().CreateLogger(), new FakeHttpClientFactory(handler));

        using (new EnvironmentOverride()
                   .Set("DOTNETPACKAGING_STUB_URL_BASE", null)
                   .Set("DOTNETPACKAGING_STUB_VERSION", null)
                   .Set("DOTNETPACKAGING_STUB_PATH", null)
                   .Set("DOTNETPACKAGING_STUB_REPO", CustomRepository)
                   .Set("DOTNETPACKAGING_STUB_CACHE", cacheDir))
        {
            var result = await provider.GetStub(rid);
            result.IsFailure.Should().BeTrue();
            result.Error.Should().Contain("Checksum mismatch");
        }

        try { if (Directory.Exists(cacheDir)) Directory.Delete(cacheDir, true); } catch { }
    }

    [Fact]
    public async Task Falls_back_to_cached_stub_when_github_api_is_unreachable()
    {
        var rid = "win-x64";
        var cacheDir = Path.Combine(Path.GetTempPath(), "dp-stub-provider-" + Guid.NewGuid());
        var cachedPath = Path.Combine(cacheDir, rid, "1.0.0", "InstallerStub.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(cachedPath)!);
        var cachedBytes = new byte[] { 0x4D, 0x5A, 0xCC };
        await File.WriteAllBytesAsync(cachedPath, cachedBytes);

        var handler = new StubHttpMessageHandler(); // returns 404 for all GitHub API requests
        var provider = new InstallerStubProvider(new LoggerConfiguration().CreateLogger(), new FakeHttpClientFactory(handler));

        using (new EnvironmentOverride()
                   .Set("DOTNETPACKAGING_STUB_URL_BASE", null)
                   .Set("DOTNETPACKAGING_STUB_VERSION", null)
                   .Set("DOTNETPACKAGING_STUB_PATH", null)
                   .Set("DOTNETPACKAGING_STUB_REPO", CustomRepository)
                   .Set("DOTNETPACKAGING_STUB_CACHE", cacheDir))
        {
            var result = await provider.GetStub(rid);
            result.IsSuccess.Should().BeTrue();
            result.Value.Should().Be(cachedPath);
            File.ReadAllBytes(result.Value).Should().Equal(cachedBytes);
        }

        try { if (Directory.Exists(cacheDir)) Directory.Delete(cacheDir, true); } catch { }
    }

    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Dictionary<string, Func<HttpResponseMessage>> responses = new(StringComparer.OrdinalIgnoreCase);
        public List<string> Requests { get; } = new();

        public void Register(string url, Func<HttpResponseMessage> factory)
        {
            responses[url] = factory;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri?.AbsoluteUri ?? string.Empty;
            Requests.Add(uri);
            if (responses.TryGetValue(uri, out var responseFactory))
            {
                var response = responseFactory();
                response.RequestMessage = request;
                return Task.FromResult(response);
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = request });
        }
    }

    private sealed class EnvironmentOverride : IDisposable
    {
        private readonly Dictionary<string, string?> previous = new();

        public EnvironmentOverride Set(string name, string? value)
        {
            previous[name] = Environment.GetEnvironmentVariable(name);
            Environment.SetEnvironmentVariable(name, value);
            return this;
        }

        public void Dispose()
        {
            foreach (var pair in previous)
            {
                Environment.SetEnvironmentVariable(pair.Key, pair.Value);
            }
        }
    }

    private class FakeHttpClientFactory : IHttpClientFactory
    {
        private readonly HttpMessageHandler handler;

        public FakeHttpClientFactory(HttpMessageHandler handler)
        {
            this.handler = handler;
        }

        public HttpClient CreateClient(string name)
        {
            return new HttpClient(handler, disposeHandler: false);
        }
    }
}
