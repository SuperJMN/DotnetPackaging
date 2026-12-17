using DotnetPackaging;
using DotnetPackaging.Publish;
using Serilog;
using Zafiro.DivineBytes;

namespace DotnetPackaging.AppImage;

public static class AppImagePackagerExtensions
{
    public static IByteSource FromProject(
        this AppImagePackager packager,
        string projectPath,
        Action<AppImagePackagerMetadata>? configure = null,
        Action<ProjectPublishRequest>? publishConfigure = null,
        ILogger? logger = null)
    {
        if (packager == null)
        {
            throw new ArgumentNullException(nameof(packager));
        }

        var metadata = new AppImagePackagerMetadata();
        configure?.Invoke(metadata);

        return packager.PublishAndPack(projectPath, metadata, publishConfigure, logger);
    }

    public static IByteSource FromPublishedProject(
        this AppImagePackager packager,
        IContainer publishedProject,
        ProjectPackagingContext context,
        AppImagePackagerMetadata? metadata = null,
        ILogger? logger = null)
    {
        if (packager == null) throw new ArgumentNullException(nameof(packager));
        if (publishedProject == null) throw new ArgumentNullException(nameof(publishedProject));
        if (context == null) throw new ArgumentNullException(nameof(context));

        var log = logger ?? Log.Logger;
        var source = metadata ?? new AppImagePackagerMetadata();
        var resolvedOptions = context.ResolveFromDirectoryOptions(source.PackageOptions);
        var resolvedMetadata = new AppImagePackagerMetadata();
        resolvedMetadata.PackageOptions.ApplyOverrides(resolvedOptions);
        source.AppImageOptions.CopyTo(resolvedMetadata.AppImageOptions);
        var preparedProject = context.EnrichPublishedProjectWithProjectAssets(publishedProject);
        return ByteSource.Defer(_ => packager.Pack(preparedProject, resolvedMetadata, log));
    }

    public static Task<Result> PackPublishedProject(
        this AppImagePackager packager,
        IContainer publishedProject,
        ProjectPackagingContext context,
        string outputPath,
        AppImagePackagerMetadata? metadata = null,
        ILogger? logger = null)
    {
        var options = metadata ?? new AppImagePackagerMetadata();
        var source = packager.FromPublishedProject(publishedProject, context, options, logger);
        return AppImageOutput.Write(source, outputPath, options.AppImageOptions.UpdateInformation);
    }

    public static Task<Result> PackProject(
        this AppImagePackager packager,
        string projectPath,
        string outputPath,
        Action<AppImagePackagerMetadata>? configure = null,
        Action<ProjectPublishRequest>? publishConfigure = null,
        ILogger? logger = null)
    {
        if (packager == null)
        {
            throw new ArgumentNullException(nameof(packager));
        }

        var metadata = new AppImagePackagerMetadata();
        configure?.Invoke(metadata);

        var source = packager.PublishAndPack(projectPath, metadata, publishConfigure, logger);
        return AppImageOutput.Write(source, outputPath, metadata.AppImageOptions.UpdateInformation);
    }

    private static IByteSource PublishAndPack(
        this AppImagePackager packager,
        string projectPath,
        AppImagePackagerMetadata metadata,
        Action<ProjectPublishRequest>? publishConfigure,
        ILogger? logger)
    {
        var publishRequest = new ProjectPublishRequest(projectPath);
        publishConfigure?.Invoke(publishRequest);

        var log = logger ?? Log.Logger;
        var publisher = new DotnetPublisher(Maybe<ILogger>.From(logger));
        var context = ProjectPackagingContext.FromProject(projectPath, log);
        if (context.IsFailure)
        {
            return ByteSource.Failed(context.Error);
        }

        return ByteSource.Using(
            _ => publisher.Publish(publishRequest),
            container => packager.FromPublishedProject(container, context.Value, metadata, log));
    }
}
