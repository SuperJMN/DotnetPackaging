using CSharpFunctionalExtensions;
using DotnetPackaging;
using DotnetPackaging.Rpm.Builder;
using Serilog;
using Zafiro.DivineBytes;

namespace DotnetPackaging.Rpm;

/// <summary>
/// RPM packager.
/// </summary>
public sealed class RpmPackager
{
    /// <summary>
    /// Creates an RPM package from a container and metadata.
    /// </summary>
    public Task<Result<IByteSource>> Pack(IContainer container, FromDirectoryOptions metadata, ILogger? logger = null)
    {
        if (container == null)
        {
            throw new ArgumentNullException(nameof(container));
        }

        if (metadata == null)
        {
            throw new ArgumentNullException(nameof(metadata));
        }

        var setup = new FromDirectoryOptions().ApplyOverrides(metadata);
        var log = logger ?? Log.Logger;

        return BuildUtils.GetExecutable(container, setup, log)
            .Bind(exec => BuildUtils.GetArch(setup, exec).Map(arch => (exec, arch)))
            .Bind(tuple => ExecutableFiles.Find(container, tuple.exec.FullPath().ToString()).Map(executables => (tuple.exec, tuple.arch, executables)))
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

                var plan = RpmLayoutBuilder.Build(container, packageMetadata, tuple.exec, tuple.executables, log);
                return await Builder.RpmPackager.CreatePackage(packageMetadata, plan);
            });
    }
}
