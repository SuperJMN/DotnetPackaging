using CSharpFunctionalExtensions;

namespace DotnetPackaging.Exe;

/// <summary>
/// The installer stub release that this version of the library is tested with. A later release, or one whose files
/// were replaced, is not used until this changes. To update it, copy the digests that GitHub shows for the release.
/// </summary>
internal sealed record PinnedStub(string AssetName, string Sha256)
{
    public const string Version = "0.0.3";

    public string Url => $"https://github.com/{InstallerStubProvider.DefaultStubRepository}/releases/download/v{Version}/{AssetName}";

    public static Result<PinnedStub> For(string rid)
    {
        return rid.ToLowerInvariant() switch
        {
            "win-x64" => new PinnedStub(
                $"dotnetpackaging.exe.installer-{Version}-windows-x86_64.exe",
                "37b471f6e3401a485a4989936380df326a696352e8bcba798177e55f80f56e30"),
            "win-arm64" => new PinnedStub(
                $"dotnetpackaging.exe.installer-{Version}-windows-arm64.exe",
                "e2c207db31fd312c0fd40140be820fd87b28bbeb4dd088e4396b004faee734f3"),
            _ => Result.Failure<PinnedStub>($"There is no installer stub for '{rid}'. Supported: win-x64 and win-arm64."),
        };
    }
}
