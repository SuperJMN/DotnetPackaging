using System.Collections.Concurrent;
using Zafiro.Commands;
using Zafiro.Mixins;
using Result = CSharpFunctionalExtensions.Result;

namespace DotnetPackaging.Publish;

public sealed class DotnetPublisher : IPublisher
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> PublishLocks = new(StringComparer.OrdinalIgnoreCase);
    private readonly ICommand command;
    private readonly Maybe<ILogger> logger;

    public DotnetPublisher() : this(Maybe<ILogger>.From(Log.Logger))
    {
    }

    public DotnetPublisher(Maybe<ILogger> logger) : this(new Command(logger.Map(x => x.ForContext("Module", "COMMAND"))), logger)
    {
    }

    public DotnetPublisher(ICommand command, Maybe<ILogger> logger)
    {
        this.command = command;
        this.logger = logger;
    }

    public async Task<Result<IDisposableContainer>> Publish(ProjectPublishRequest request)
    {
        var projectKey = System.IO.Path.GetFullPath(request.ProjectPath);
        var gate = PublishLocks.GetOrAdd(projectKey, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        try
        {
            logger.Information("Preparing to publish project {ProjectPath}", request.ProjectPath);

            // Validate that RID is provided when SelfContained is true
            if (request.SelfContained && !request.Rid.HasValue)
            {
                var error = $"RID is required when publishing self-contained applications. Please specify a RID for project {request.ProjectPath}";
                logger.Error(error);
                return Result.Failure<IDisposableContainer>(error);
            }

            var outputDirResult = PrepareOutputDirectory();
            if (outputDirResult.IsFailure)
            {
                return Result.Failure<IDisposableContainer>(outputDirResult.Error);
            }

            var outputDir = outputDirResult.Value;
            var args = BuildArgs(request, outputDir);
            LogPublishConfiguration(request);

            var run = await command.Execute(
                "dotnet",
                args,
                environmentVariables: new Dictionary<string, string>
                {
                    ["MSBUILDDISABLENODEREUSE"] = "1"
                });
            if (run.IsFailure)
            {
                var errorSummary = ExtractPublishErrors(run.Error);
                logger.Error("dotnet publish failed for {ProjectPath}", request.ProjectPath);
                
                if (!string.IsNullOrEmpty(errorSummary))
                {
                    logger.Error("Build errors:\n{ErrorSummary}", errorSummary);
                    return Result.Failure<IDisposableContainer>($"dotnet publish failed. Build errors:\n{errorSummary}");
                }
                
                return Result.Failure<IDisposableContainer>($"dotnet publish failed: {run.Error}");
            }

            logger.Information("dotnet publish completed for {ProjectPath}", request.ProjectPath);

            var name = await DeriveName(request.ProjectPath, request.Framework);
            logger.Information("Publish succeeded for {ProjectPath} (Name: {Name})", request.ProjectPath, name.GetValueOrDefault("unknown"));

            return Result.Success<IDisposableContainer>(new DisposableDirectoryContainer(outputDir, logger.GetValueOrDefault(Log.Logger)));
        }
        catch (Exception ex)
        {
            logger.Error(ex, "Unexpected failure during publish for {ProjectPath}", request.ProjectPath);
            return Result.Failure<IDisposableContainer>($"Unexpected error during publish: {ex.Message}");
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<Maybe<string>> DeriveName(string projectPath, string? framework)
    {
        try
        {
            // Try to get AssemblyName from project properties
            var args = $"msbuild \"{projectPath}\" -getProperty:AssemblyName";
            if (!string.IsNullOrWhiteSpace(framework))
                args += $" -p:TargetFramework={QuoteValue(framework)}";
            var assemblyNameResult = await command.Execute("dotnet", args);
            if (assemblyNameResult.IsSuccess)
            {
                var output = string.Join("", assemblyNameResult.Value).Trim();
                if (!string.IsNullOrWhiteSpace(output))
                {
                    logger.Debug("Detected AssemblyName: {AssemblyName}", output);
                    return Maybe<string>.From(output);
                }
            }
        }
        catch (Exception ex)
        {
            logger.Tap(l => l.Warning(ex, "Failed to retrieve AssemblyName property"));
        }

        try
        {
            var fileName = System.IO.Path.GetFileNameWithoutExtension(projectPath);
            return string.IsNullOrWhiteSpace(fileName) ? Maybe<string>.None : Maybe<string>.From(fileName);
        }
        catch
        {
            return Maybe<string>.None;
        }
    }

    private Result<string> PrepareOutputDirectory()
    {
        return Result.Try(() =>
        {
            var outputDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"dp-publish-{Guid.NewGuid():N}");
            System.IO.Directory.CreateDirectory(outputDir);
            logger.Debug("Using temporary publish directory {Directory}", outputDir);
            return outputDir;
        }, ex =>
        {
            logger.Error(ex, "Unable to create temporary publish directory");
            return $"Unable to create publish directory: {ex.Message}";
        });
    }

    private void LogPublishConfiguration(ProjectPublishRequest request)
    {
        var ridDisplay = request.Rid.Match(
            value => value,
            () => "(default)");
        logger.Information(
            "Executing dotnet publish for {ProjectPath} | Configuration: {Configuration} | Self-contained: {SelfContained} | Single-file: {SingleFile} | Trimmed: {Trimmed} | RID: {Rid}",
            request.ProjectPath,
            request.Configuration,
            request.SelfContained,
            request.SingleFile,
            request.Trimmed,
            ridDisplay);
    }

    private static string ExtractPublishErrors(string fullOutput)
    {
        if (string.IsNullOrWhiteSpace(fullOutput))
        {
            return string.Empty;
        }

        var lines = fullOutput.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        var errorLines = new List<string>();
        var seenErrors = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Patterns to identify error and warning lines
        foreach (var line in lines)
        {
            var trimmedLine = line.Trim();
            
            // Skip empty lines and common noise
            if (string.IsNullOrWhiteSpace(trimmedLine))
                continue;

            // Capture error lines (CS####, MSB####, NETSDK####, etc.)
            if (trimmedLine.Contains(": error ") || 
                trimmedLine.Contains(": warning ") ||
                System.Text.RegularExpressions.Regex.IsMatch(trimmedLine, @"\b(CS\d{4}|MSB\d{4}|NETSDK\d{4})\b"))
            {
                if (seenErrors.Add(trimmedLine))
                {
                    errorLines.Add(trimmedLine);
                }
            }
            // Capture "Build FAILED" summary line
            else if (trimmedLine.Contains("Build FAILED", StringComparison.OrdinalIgnoreCase))
            {
                if (seenErrors.Add(trimmedLine))
                {
                    errorLines.Add(trimmedLine);
                }
            }
        }

        // If we found specific errors, return them
        if (errorLines.Count > 0)
        {
            // Limit to first 20 errors to avoid overwhelming output
            var limitedErrors = errorLines.Take(20);
            return string.Join(Environment.NewLine, limitedErrors);
        }

        // If no specific errors found, return the last portion of the output
        // which usually contains the summary
        var lastLines = lines.Reverse().Take(30).Reverse();
        return string.Join(Environment.NewLine, lastLines);
    }

    private static string QuoteValue(string value) => $"\"{value.Replace("\"", "\\\"")}\"";

    private static string BuildArgs(ProjectPublishRequest r, string outputDir)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append($"publish \"{r.ProjectPath}\" ");
        sb.Append($"-c {r.Configuration} ");
        sb.Append("-m:1 ");
        sb.Append("/nr:false ");

        if (!string.IsNullOrWhiteSpace(r.Framework))
        {
            sb.Append($"--framework {QuoteValue(r.Framework)} ");
        }

        if (r.Rid.HasValue)
        {
            sb.Append($"-r {r.Rid.Value} ");
        }

        sb.Append(r.SelfContained ? "--self-contained true " : "--self-contained false ");
        sb.Append("/p:UseSharedCompilation=false ");
        if (r.SingleFile) sb.Append("/p:PublishSingleFile=true ");
        if (r.Trimmed) sb.Append("/p:PublishTrimmed=true ");
        if (r.MsBuildProperties is not null)
        {
            foreach (var kv in r.MsBuildProperties)
            {
                sb.Append($" /p:{kv.Key}={QuoteValue(kv.Value)}");
            }
        }
        sb.Append($" -o \"{outputDir}\"");
        return sb.ToString();
    }

}
