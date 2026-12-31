using CSharpFunctionalExtensions;
using Serilog;
using Zafiro.DivineBytes;

namespace DotnetPackaging.Deb.Builder;

internal class FromContainer
{
    private readonly IContainer root;
    private readonly FromDirectoryOptions setup;
    private readonly Maybe<string> containerName;
    private readonly ILogger logger;

    public FromContainer(IContainer root, FromDirectoryOptions setup, Maybe<string> containerName, ILogger? logger = null)
    {
        this.root = root;
        this.setup = setup;
        this.containerName = containerName;
        this.logger = logger ?? Log.Logger;
    }

    public async Task<Result<Archives.Deb.DebFile>> Build()
    {
        var executableResult = await BuildUtils.GetExecutable(root, setup, logger);
        if (executableResult.IsFailure)
        {
            return Result.Failure<Archives.Deb.DebFile>(executableResult.Error);
        }

        var executable = executableResult.Value;

        var architectureResult = await BuildUtils.GetArch(setup, executable);
        if (architectureResult.IsFailure)
        {
            return Result.Failure<Archives.Deb.DebFile>(architectureResult.Error);
        }

        var architecture = architectureResult.Value;
        logger.Information("Architecture resolved to {Arch}", architecture);

        var executables = await ExecutableFiles.Find(root, executable.FullPath().ToString());
        if (executables.IsFailure)
        {
            return Result.Failure<Archives.Deb.DebFile>(executables.Error);
        }

        var metadata = await BuildUtils.CreateMetadata(setup, root, architecture, executable, setup.IsTerminal.GetValueOrDefault(false), containerName, logger);
        var entries = TarEntryBuilder.From(root, metadata, executable, executables.Value, logger).ToArray();

        return Result.Success(new Archives.Deb.DebFile(metadata, entries));
    }
}
