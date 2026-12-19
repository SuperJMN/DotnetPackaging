namespace DotnetPackaging;

internal static class LinuxPackageVersion
{
    // Reserve hyphens for the package revision and ignore SemVer build metadata.
    public static (string Release, string Prerelease) Split(string semVer)
    {
        var withoutBuild = semVer.Split('+', 2)[0];
        var parts = withoutBuild.Split('-', 2);
        return (parts[0], parts.Length > 1 ? parts[1].Replace('-', '.') : string.Empty);
    }

    // Both dpkg and RPM sort a tilde before the end of the release version.
    public static string ForDebAndRpm(string semVer)
    {
        var (release, prerelease) = Split(semVer);
        return prerelease.Length == 0 ? release : $"{release}~{prerelease}";
    }
}
