using System.Text;
using Serilog;
using Zafiro.DivineBytes;
using DivinePath = Zafiro.DivineBytes.Path;

namespace DotnetPackaging.Arch;

internal static class ArchLayoutBuilder
{
    public static ArchLayout Build(
        IContainer container,
        PackageMetadata metadata,
        INamedByteSourceWithPath executable,
        ILogger logger)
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
            entries.Add(new ArchEntry(
                $"usr/share/applications/{metadata.DesktopFileName}",
                0b110_100_100,
                DesktopEntryGenerator.Generate(metadata, executablePath, metadata.InstalledIconName, logger)));
            entries.Add(TextEntry(
                $"usr/share/metainfo/{metadata.MetainfoFileName}",
                TextTemplates.AppStream(metadata, logger)));
        }
        entries.Add(TextEntry($"usr/bin/{package}", TextTemplates.RunScript(executablePath), executable: true));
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
        AddDirectories(entries);
        return new ArchLayout(entries
            .OrderBy(entry => entry.Path, StringComparer.Ordinal)
            .ThenBy(entry => entry.IsDirectory ? 0 : 1)
            .ToList());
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
        var pkgVersion = ArchPackageVersion.From(metadata.Version) + "-1";
        var size = entries.Sum(entry => entry.Content?.KnownLength().GetValueOrDefault(0) ?? 0);
        var lines = new List<string>
        {
            $"pkgname = {metadata.Package.ToLowerInvariant()}",
            $"pkgbase = {metadata.Package.ToLowerInvariant()}",
            $"pkgver = {pkgVersion}",
            $"pkgdesc = {OneLine(metadata.Summary.GetValueOrDefault(metadata.Description.GetValueOrDefault(metadata.Name)))}",
            $"builddate = {metadata.ModificationTime.ToUnixTimeSeconds()}",
            $"size = {size}",
            $"arch = {arch}",
            $"license = {metadata.License.GetValueOrDefault("LicenseRef-custom")}",
        };
        var url = ResolveUrl(metadata);
        if (url is not null)
            lines.Insert(4, $"url = {url}");
        var packager = ResolvePackager(metadata);
        if (packager is not null)
            lines.Insert(5, $"packager = {packager}");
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

    private static void AddDirectories(List<ArchEntry> entries)
    {
        var paths = entries
            .SelectMany(entry => ParentPaths(entry.Path))
            .Distinct(StringComparer.Ordinal)
            .Where(path => entries.All(entry => entry.Path != path))
            .ToList();
        entries.AddRange(paths.Select(path => new ArchEntry(path, 0b111_101_101, null, true)));
    }

    private static IEnumerable<string> ParentPaths(string path)
    {
        var separator = path.LastIndexOf('/');
        while (separator > 0)
        {
            yield return path[..separator];
            separator = path.LastIndexOf('/', separator - 1);
        }
    }

    private static string? ResolvePackager(PackageMetadata metadata)
    {
        var maintainer = metadata.Maintainer.GetValueOrDefault();
        if (!string.IsNullOrWhiteSpace(maintainer)
            && !string.Equals(maintainer, BuildUtils.DefaultMaintainer, StringComparison.Ordinal))
            return maintainer;
        var vendor = metadata.Vendor.GetValueOrDefault();
        return string.IsNullOrWhiteSpace(vendor) ? null : vendor;
    }

    private static string? ResolveUrl(PackageMetadata metadata) =>
        metadata.Url.HasValue ? metadata.Url.Value.ToString()
            : metadata.Homepage.HasValue ? metadata.Homepage.Value.ToString()
            : null;
}

internal sealed record ArchLayout(IReadOnlyList<ArchEntry> Entries);
internal sealed record ArchEntry(string Path, int Mode, IByteSource? Content, bool IsDirectory = false);
