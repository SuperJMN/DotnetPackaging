using CSharpFunctionalExtensions;
using DotnetPackaging;
using DotnetPackaging.Publish;
using Zafiro.DivineBytes;
using System.IO;
using System.Diagnostics;
using Serilog;
using Serilog.Context;

namespace DotnetPackaging.Tool.Commands;

public static class ExecutionWrapper
{
    public static async Task ExecuteWithLogging(string commandName, string target, Func<ILogger, Task> action)
    {
        using var scope = LogContext.PushProperty("Command", commandName);
        var stopwatch = Stopwatch.StartNew();
        Log.Information("{Command} started for {Target}", commandName, target);
        var logger = Log.ForContext("Command", commandName).ForContext("Target", target);
        try
        {
            await action(logger);
            Log.Information("{Command} completed for {Target} in {Elapsed}", commandName, target, stopwatch.Elapsed);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "{Command} failed for {Target}", commandName, target);
            throw;
        }
    }

    public static Task ExecuteWithPublishedProject(
        string commandName,
        string outputFile,
        FileInfo projectFile,
        string? architecture,
        Func<string?, string, Result<string>> ridResolver,
        bool selfContained,
        string configuration,
        bool singleFile,
        bool trimmed,
        Func<IDisposableContainer, ILogger, Result<IByteSource>> packager) =>
        ExecuteWithPublishedProject(commandName, outputFile, projectFile, architecture, ridResolver,
            selfContained, configuration, singleFile, trimmed, packager, framework: null);

    public static Task ExecuteWithPublishedProject(
        string commandName,
        string outputFile,
        FileInfo projectFile,
        string? architecture,
        Func<string?, string, Result<string>> ridResolver,
        bool selfContained,
        string configuration,
        bool singleFile,
        bool trimmed,
        Func<IDisposableContainer, ILogger, Result<IByteSource>> packager,
        string? framework) =>
        ExecuteWithPublishedProjectAsync(commandName, outputFile, projectFile, architecture, ridResolver,
            selfContained, configuration, singleFile, trimmed,
            (container, logger) => Task.FromResult(packager(container, logger)), framework);

    public static Task ExecuteWithPublishedProjectAsync(
        string commandName,
        string outputFile,
        FileInfo projectFile,
        string? architecture,
        Func<string?, string, Result<string>> ridResolver,
        bool selfContained,
        string configuration,
        bool singleFile,
        bool trimmed,
        Func<IDisposableContainer, ILogger, Task<Result<IByteSource>>> packager) =>
        ExecuteWithPublishedProjectAsync(commandName, outputFile, projectFile, architecture, ridResolver,
            selfContained, configuration, singleFile, trimmed, packager, framework: null);

    public static async Task ExecuteWithPublishedProjectAsync(
        string commandName,
        string outputFile,
        FileInfo projectFile,
        string? architecture,
        Func<string?, string, Result<string>> ridResolver,
        bool selfContained,
        string configuration,
        bool singleFile,
        bool trimmed,
        Func<IDisposableContainer, ILogger, Task<Result<IByteSource>>> packager,
        string? framework)
    {
        await ExecuteWithLogging(commandName, outputFile, async logger =>
        {
            var ridResult = ridResolver(architecture, commandName);
            if (ridResult.IsFailure)
            {
                logger.Error("Invalid architecture: {Error}", ridResult.Error);
                Environment.ExitCode = 1;
                return;
            }

            var publisher = new DotnetPublisher(Maybe<ILogger>.From(logger));
            var req = new ProjectPublishRequest(projectFile.FullName)
            {
                Rid = Maybe<string>.From(ridResult.Value),
                SelfContained = selfContained,
                Configuration = configuration,
                Framework = framework,
                SingleFile = singleFile,
                Trimmed = trimmed
            };

            var lazyPackage = ByteSource.Using(
                _ => publisher.Publish(req),
                container => ByteSource.Defer(_ => packager(container, logger)));

            var writeResult = await lazyPackage.WriteTo(outputFile);
            if (writeResult.IsFailure)
            {
                logger.Error("Failed: {Error}", writeResult.Error);
                Environment.ExitCode = 1;
                return;
            }

            logger.Information("{OutputFile}", outputFile);
        });
    }
}
