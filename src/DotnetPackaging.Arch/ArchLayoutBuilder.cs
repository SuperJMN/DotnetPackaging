using System.Text;
using Zafiro.DivineBytes;
using DivinePath = Zafiro.DivineBytes.Path;

namespace DotnetPackaging.Arch;

internal static class ArchLayoutBuilder
{
    public static ArchLayout Build(
        IContainer container,
        PackageMetadata metadata,
        INamedByteSourceWithPath executable)
    {
        var package = metadata.Package.ToLowerInvariant();
        var appDir = $"opt/{package}";
        var executableRelative = executable.Path == DivinePath.Empty
            ? executable.Name
            : executable.FullPath().ToString();
        var executablePath = $"/{appDir}/{executableRelative}".Replace('\\', '/');
        var entries = container.ResourcesWithPathsRecursive()
            .Select(resource => new ArchEntry(
                $"{appDir}/{Relative(resource)}".Replace('\\', '/'),
                IsExecutable(resource, executable) ? 0b111_101_101 : 0b110_100_100,
                resource))
            .ToList();

        if (!metadata.Service.HasValue)
        {
            entries.Add(TextEntry(
                $"usr/share/applications/{package}.desktop",
                TextTemplates.DesktopFileContents(executablePath, metadata)));
        }
        entries.Add(TextEntry($"usr/bin/{package}", TextTemplates.RunScript(executablePath), executable: true));
        entries.Add(TextEntry(
            $"usr/share/metainfo/{package}.metainfo.xml",
            TextTemplates.AppStream(metadata)));
        if (metadata.Service.HasValue)
        {
            entries.Add(TextEntry(
                $"usr/lib/systemd/system/{package}.service",
                TextTemplates.SystemdUnitFile(executablePath, "/" + appDir, metadata)));
            entries.Add(TextEntry(".INSTALL", ArchInstallScript.Build(package)));
        }
        foreach (var icon in metadata.IconFiles)
            entries.Add(new ArchEntry(icon.Key.TrimStart('/').Replace('\\', '/'), 0b110_100_100, icon.Value));

        var pkgInfo = BuildPkgInfo(metadata, entries);
        entries.Add(new ArchEntry(".PKGINFO", 0b110_100_100, ByteSource.FromString(pkgInfo, Encoding.UTF8)));
        return new ArchLayout(entries.OrderBy(entry => entry.Path, StringComparer.Ordinal).ToList());
    }

    internal static class ArchInstallScript
    {
        public static string Build(string package) => $$"""
            post_install() {
              systemctl daemon-reload
              systemctl enable {{package}}.service
              systemctl start {{package}}.service
            }

            post_upgrade() {
              systemctl daemon-reload
              systemctl try-restart {{package}}.service
            }

            pre_remove() {
              systemctl stop {{package}}.service 2>/dev/null || true
              systemctl disable {{package}}.service 2>/dev/null || true
            }

            post_remove() {
              systemctl daemon-reload
            }
            """.ReplaceLineEndings("\n");
    }

    private static string BuildPkgInfo(PackageMetadata metadata, IReadOnlyList<ArchEntry> entries)
    {
        var arch = metadata.Architecture.PackagePrefix;
        var pkgVersion = metadata.Version.Replace('-', '_') + "-1";
        var size = entries.Sum(entry => entry.Content.KnownLength().GetValueOrDefault(0));
        var lines = new List<string>
        {
            $"pkgname = {metadata.Package.ToLowerInvariant()}",
            $"pkgbase = {metadata.Package.ToLowerInvariant()}",
            $"pkgver = {pkgVersion}",
            $"pkgdesc = {OneLine(metadata.Summary.GetValueOrDefault(metadata.Description.GetValueOrDefault(metadata.Name)))}",
            $"url = {ResolveUrl(metadata)}",
            $"builddate = {metadata.ModificationTime.ToUnixTimeSeconds()}",
            $"packager = {metadata.Maintainer.GetValueOrDefault(metadata.Vendor.GetValueOrDefault("DotnetPackaging"))}",
            $"size = {size}",
            $"arch = {arch}",
            $"license = {metadata.License.GetValueOrDefault("custom")}",
        };
        if (metadata.Service.HasValue)
            lines.Add("install = .INSTALL");
        return string.Join('\n', lines) + '\n';
    }

    private static bool IsExecutable(INamedByteSourceWithPath candidate, INamedByteSourceWithPath executable) =>
        candidate.Name.Equals(executable.Name, StringComparison.Ordinal)
        && candidate.Path.Value == executable.Path.Value;

    private static string Relative(INamedByteSourceWithPath resource) =>
        resource.Path == DivinePath.Empty ? resource.Name : resource.FullPath().ToString();

    private static ArchEntry TextEntry(string path, string text, bool executable = false) =>
        new(path, executable ? 0b111_101_101 : 0b110_100_100, ByteSource.FromString(text, Encoding.UTF8));

    private static string OneLine(string value) => value.ReplaceLineEndings(" ");

    private static string ResolveUrl(PackageMetadata metadata) =>
        metadata.Url.HasValue ? metadata.Url.Value.ToString()
            : metadata.Homepage.HasValue ? metadata.Homepage.Value.ToString()
            : "https://localhost";
}

internal sealed record ArchLayout(IReadOnlyList<ArchEntry> Entries);
internal sealed record ArchEntry(string Path, int Mode, IByteSource Content);
