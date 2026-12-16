using DotnetPackaging;
using DotnetPackaging.AppImage.Core;
using Serilog;
using Zafiro.DivineBytes;

namespace DotnetPackaging.AppImage;

/// <summary>
/// AppImage packager.
/// </summary>
public sealed class AppImagePackager
{
    private readonly AppImageFactory factory;

    public AppImagePackager(IRuntimeProvider? runtimeProvider = null)
    {
        factory = new AppImageFactory(runtimeProvider);
    }

    /// <summary>
    /// Creates an AppImage from a container and metadata.
    /// </summary>
    public Task<Result<IByteSource>> Pack(IContainer container, AppImagePackagerMetadata metadata, ILogger? logger = null)
    {
        if (container == null)
        {
            throw new ArgumentNullException(nameof(container));
        }

        if (metadata == null)
        {
            throw new ArgumentNullException(nameof(metadata));
        }

        var log = logger ?? Log.Logger;
        var setup = new FromDirectoryOptions().ApplyOverrides(metadata.PackageOptions);
        var appImageOptions = CopyOptions(metadata.AppImageOptions, setup.Icon);

        return BuildUtils.GetExecutable(container, setup, log)
            .Bind(exec => BuildUtils.GetArch(setup, exec).Map(arch => (exec, arch)))
            .Bind(async tuple =>
            {
                var packageMetadata = await BuildUtils.CreateMetadata(
                    setup,
                    container,
                    tuple.arch,
                    tuple.exec,
                    setup.IsTerminal.GetValueOrDefault(false),
                    Maybe<string>.None,
                    log);

                var appImageResult = await factory.Create(container, packageMetadata, tuple.exec, tuple.arch, appImageOptions, log);
                return await appImageResult.Bind(appImage => appImage.ToByteSource());
            });
    }

    private static AppImageOptions CopyOptions(AppImageOptions source, Maybe<IIcon> icon)
    {
        return new AppImageOptions
        {
            IconNameOverride = source.IconNameOverride,
            Icon = icon
        };
    }
}
