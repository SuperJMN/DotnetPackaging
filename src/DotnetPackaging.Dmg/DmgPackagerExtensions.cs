using CSharpFunctionalExtensions;
using DotnetProjectKit;
using DotnetPackaging;
using DotnetPackaging.Publish;
using Serilog;
using Zafiro.DivineBytes;

namespace DotnetPackaging.Dmg;

public static class DmgPackagerExtensions
{
    public static IByteSource FromProject(
        this DmgPackager packager,
        string projectPath,
        Action<DmgPackagerMetadata>? configure = null,
        Action<ProjectPublishRequest>? publishConfigure = null,
        ILogger? logger = null)
    {
        if (packager == null)
        {
            throw new ArgumentNullException(nameof(packager));
        }

        var metadata = new DmgPackagerMetadata();
        configure?.Invoke(metadata);

        var publishRequest = new ProjectPublishRequest(projectPath);
        publishConfigure?.Invoke(publishRequest);

        var log = logger ?? Log.Logger;
        var publisher = new DotnetPublisher(Maybe<ILogger>.From(logger));
        var context = ProjectPackagingContext.FromProject(projectPath, log);
        if (context.IsFailure)
        {
            return PackagingByteSource.FromFailure(context.Error);
        }

        return ByteSource.FromDisposableAsync(
            () => publisher.Publish(publishRequest),
            container => packager.FromPublishedProject(container, context.Value, metadata, log));
    }

    public static IByteSource FromPublishedProject(
        this DmgPackager packager,
        IContainer publishedProject,
        ProjectPackagingContext context,
        DmgPackagerMetadata? metadata = null,
        ILogger? logger = null)
    {
        if (packager == null) throw new ArgumentNullException(nameof(packager));
        if (publishedProject == null) throw new ArgumentNullException(nameof(publishedProject));
        if (context == null) throw new ArgumentNullException(nameof(context));

        var log = logger ?? Log.Logger;
        var resolved = ResolveFromProject(metadata ?? new DmgPackagerMetadata(), context);
        if (publishedProject is DisposableDirectoryContainer publishedDirectory)
        {
            return PackagingByteSource.FromResultFactory(() =>
                packager.PackDirectory(new DirectoryInfo(publishedDirectory.OutputPath), resolved, log));
        }

        return PackagingByteSource.FromResultFactory(() => packager.Pack(publishedProject, resolved, log));
    }

    public static Task<Result> PackPublishedProject(
        this DmgPackager packager,
        IContainer publishedProject,
        ProjectPackagingContext context,
        string outputPath,
        DmgPackagerMetadata? metadata = null,
        ILogger? logger = null)
    {
        var source = packager.FromPublishedProject(publishedProject, context, metadata, logger);
        return source.WriteTo(outputPath);
    }

    public static Task<Result> PackProject(
        this DmgPackager packager,
        string projectPath,
        string outputPath,
        Action<DmgPackagerMetadata>? configure = null,
        Action<ProjectPublishRequest>? publishConfigure = null,
        ILogger? logger = null)
    {
        var source = packager.FromProject(projectPath, configure, publishConfigure, logger);
        return source.WriteTo(outputPath);
    }

    private static DmgPackagerMetadata ResolveFromProject(DmgPackagerMetadata source, ProjectPackagingContext context)
    {
        var inferred = context.InferExecutableName();
        return ResolveFromProject(source, inferred, context.ApplicationInfo, context.ProjectFile.Directory);
    }

    private static DmgPackagerMetadata ResolveFromProject(
        DmgPackagerMetadata source,
        Maybe<string> inferred,
        Maybe<ApplicationInfo> applicationInfo = default,
        DirectoryInfo? projectDirectory = null)
    {
        var resolvedVolumeName = source.VolumeName.HasValue
            ? source.VolumeName
            : applicationInfo.HasValue || inferred.HasValue
                ? Maybe.From(ApplicationNameResolver.FromProject(source.VolumeName, applicationInfo, inferred.GetValueOrDefault("Application")))
                : Maybe<string>.None;

        var resolvedIconIcns = source.Icon.HasValue
            ? source.IconIcns
            : source.IconIcns.Or(() => FindProjectIcns(projectDirectory));

        return new DmgPackagerMetadata
        {
            VolumeName = resolvedVolumeName,
            ExecutableName = source.ExecutableName.Or(inferred),
            Compress = source.Compress,
            AddApplicationsSymlink = source.AddApplicationsSymlink,
            IncludeDefaultLayout = source.IncludeDefaultLayout,
            Icon = source.Icon,
            IconIcns = resolvedIconIcns,
            InfoPlist = source.InfoPlist.Or(() => FindProjectInfoPlist(projectDirectory)),
            BundleIdentifier = source.BundleIdentifier.Or(applicationInfo.Map(info => (info.PackageId ?? info.PackageName).Value)),
            BundleVersion = source.BundleVersion.Or(applicationInfo.Map(info => info.Version.Value)),
            Vendor = source.Vendor.Or(applicationInfo.Bind(info => Maybe<string>.From(info.Company?.Value)))
        };
    }

    private static Maybe<IByteSource> FindProjectIcns(DirectoryInfo? projectDirectory)
    {
        if (projectDirectory == null || !projectDirectory.Exists)
        {
            return Maybe<IByteSource>.None;
        }

        var preferredNames = new[] { "icon.icns", "app.icns", "AppIcon.icns" };
        var directoriesToSearch = new List<string> { projectDirectory.FullName };
        var assetsDir = System.IO.Path.Combine(projectDirectory.FullName, "Assets");
        if (Directory.Exists(assetsDir))
        {
            directoriesToSearch.Add(assetsDir);
        }

        foreach (var dir in directoriesToSearch)
        {
            foreach (var name in preferredNames)
            {
                var path = System.IO.Path.Combine(dir, name);
                if (File.Exists(path))
                {
                    return Maybe<IByteSource>.From(FileByteSource.OpenRead(path));
                }
            }

            var anyIcns = Directory.EnumerateFiles(dir, "*.icns", SearchOption.TopDirectoryOnly)
                .FirstOrDefault(path => !System.IO.Path.GetFileName(path)!.Equals(".VolumeIcon.icns", StringComparison.OrdinalIgnoreCase));
            if (anyIcns != null)
            {
                return Maybe<IByteSource>.From(FileByteSource.OpenRead(anyIcns));
            }
        }

        return Maybe<IByteSource>.None;
    }

    private static Maybe<IByteSource> FindProjectInfoPlist(DirectoryInfo? projectDirectory)
    {
        if (projectDirectory == null)
        {
            return Maybe<IByteSource>.None;
        }

        var path = System.IO.Path.Combine(projectDirectory.FullName, "Info.plist");
        return File.Exists(path)
            ? Maybe<IByteSource>.From(FileByteSource.OpenRead(path))
            : Maybe<IByteSource>.None;
    }
}
