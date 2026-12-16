namespace DotnetPackaging.Arch;

/// <summary>
/// Maps a SemVer version to a pacman <c>pkgver</c> that <c>vercmp</c> orders like SemVer.
/// </summary>
/// <remarks>
/// pacman forbids hyphens in <c>pkgver</c>, and <c>vercmp</c> only treats what follows a release as older
/// when it starts with a letter right after the release (<c>1.0.0beta &lt; 1.0.0</c>, but <c>1.0.0.1 &gt; 1.0.0</c>).
/// So the prerelease is attached to the release without a separator, prefixed with <c>A</c> when it starts
/// with a digit (<c>1.0.0-1</c> becomes <c>1.0.0A1</c>, not <c>1.0.01</c>), and its own hyphens become dots.
/// <c>vercmp</c> compares letters with <c>strcmp</c>, and <c>A</c> is the lowest letter, so numeric prereleases
/// stay before alphanumeric ones (<c>1.0.0A1 &lt; 1.0.0beta</c>) as in SemVer, and a realistic label such as
/// <c>pre1</c> does not map to the same <c>pkgver</c>.
/// Build metadata does not take part in SemVer precedence, so it is dropped.
/// </remarks>
internal static class ArchPackageVersion
{
    private const string NumericPrereleaseMarker = "A";

    public static string From(string semVer)
    {
        var withoutBuild = semVer.Split('+', 2)[0];
        var parts = withoutBuild.Split('-', 2);
        var release = parts[0];
        var prerelease = parts.Length > 1 ? parts[1].Replace('-', '.') : string.Empty;
        if (prerelease.Length == 0)
        {
            return release;
        }

        return char.IsAsciiDigit(prerelease[0])
            ? release + NumericPrereleaseMarker + prerelease
            : release + prerelease;
    }
}
