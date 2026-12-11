using CSharpFunctionalExtensions;
using DotnetPackaging.Publish;
using Serilog;
using Zafiro.DivineBytes;

namespace DotnetPackaging.Arch;

public static class ArchPackagerExtensions
{
    public static IByteSource FromProject(
        this ArchPackager packager,
        string projectPath,
        Action<FromDirectoryOptions>? configure = null,
        Action<ProjectPublishRequest>? publishConfigure = null,
        ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(packager);
        var options = new FromDirectoryOptions();
        configure?.Invoke(options);
        var publishRequest = new ProjectPublishRequest(projectPath);
        publishConfigure?.Invoke(publishRequest);
        var log = logger ?? Log.Logger;
        var publisher = new DotnetPublisher(Maybe<ILogger>.From(logger));
        var context = ProjectPackagingContext.FromProject(projectPath, log);
        if (context.IsFailure)
            return PackagingByteSource.FromFailure(context.Error);
        return ByteSource.FromDisposableAsync(
            () => publisher.Publish(publishRequest),
            container => packager.FromPublishedProject(container, context.Value, options, log));
    }

    public static IByteSource FromPublishedProject(
        this ArchPackager packager,
        IContainer publishedProject,
        ProjectPackagingContext context,
        FromDirectoryOptions? overrides = null,
        ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(packager);
        ArgumentNullException.ThrowIfNull(publishedProject);
        ArgumentNullException.ThrowIfNull(context);
        var resolved = context.ResolveFromDirectoryOptions(overrides ?? new FromDirectoryOptions());
        var preparedProject = context.EnrichPublishedProjectWithProjectAssets(publishedProject);
        return PackagingByteSource.FromResultFactory(
            () => packager.Pack(preparedProject, resolved, logger ?? Log.Logger));
    }

    public static Task<Result> PackPublishedProject(
        this ArchPackager packager,
        IContainer publishedProject,
        ProjectPackagingContext context,
        string outputPath,
        FromDirectoryOptions? overrides = null,
        ILogger? logger = null) =>
        packager.FromPublishedProject(publishedProject, context, overrides, logger).WriteTo(outputPath);

    public static Task<Result> PackProject(
        this ArchPackager packager,
        string projectPath,
        string outputPath,
        Action<FromDirectoryOptions>? configure = null,
        Action<ProjectPublishRequest>? publishConfigure = null,
        ILogger? logger = null) =>
        packager.FromProject(projectPath, configure, publishConfigure, logger).WriteTo(outputPath);
}
