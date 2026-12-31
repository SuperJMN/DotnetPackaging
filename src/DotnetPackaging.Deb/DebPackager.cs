using CSharpFunctionalExtensions;
using DotnetPackaging;
using DotnetPackaging.Deb.Archives.Deb;
using DotnetPackaging.Deb.Builder;
using Serilog;
using Zafiro.DivineBytes;

namespace DotnetPackaging.Deb;

/// <summary>
/// Debian packager.
/// </summary>
public sealed class DebPackager
{
    /// <summary>
    /// Creates a .deb package from a container and metadata.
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

                if (!char.IsAsciiLetterOrDigit(packageMetadata.Package[0]))
                {
                    return Result.Failure<IByteSource>($"Debian package name '{packageMetadata.Package}' must start with an ASCII letter or digit.");
                }

                var entries = TarEntryBuilder.From(container, packageMetadata, tuple.exec, tuple.executables, log).ToArray();
                var scripts = BuildMaintainerScripts(packageMetadata);
                var deb = new Archives.Deb.DebFile(packageMetadata, entries, scripts);
                return Result.Success<IByteSource>(DebMixin.ToByteSource(deb));
            });
    }

    private static MaintainerScripts BuildMaintainerScripts(PackageMetadata metadata)
    {
        if (!metadata.Service.HasValue)
        {
            return MaintainerScripts.None;
        }

        return new MaintainerScripts(
            PostInst: TextTemplates.PostInstScript(metadata.Package),
            PreRm: TextTemplates.PreRmScript(metadata.Package),
            PostRm: TextTemplates.PostRmScript(metadata.Package));
    }
}
