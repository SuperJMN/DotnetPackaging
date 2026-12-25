using CSharpFunctionalExtensions;
using DotnetPackaging;
using Serilog;
using Zafiro.DivineBytes;

namespace DotnetPackaging.Arch;

/// <summary>Builds installable Arch Linux packages for Arch and Omarchy.</summary>
public sealed class ArchPackager
{
    public Task<Result<IByteSource>> Pack(
        IContainer container,
        FromDirectoryOptions metadata,
        ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(container);
        ArgumentNullException.ThrowIfNull(metadata);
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
                var layout = ArchLayoutBuilder.Build(container, packageMetadata, tuple.exec, tuple.executables, log);
                return Result.Success<IByteSource>(
                    ArchArchiveWriter.Build(packageMetadata, layout));
            });
    }
}
