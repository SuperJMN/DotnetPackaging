namespace DotnetPackaging;

internal static class DebRpmPackageVersion
{
    // Both dpkg and RPM sort a tilde before the end of the release version.
    // Reserve hyphens for the package revision and ignore SemVer build metadata.
    public static string From(string semVer)
    {
        var withoutBuild = semVer.Split('+', 2)[0];
        var parts = withoutBuild.Split('-', 2);
        return parts.Length == 1 ? withoutBuild : $"{parts[0]}~{parts[1].Replace('-', '.')}";
    }
}
