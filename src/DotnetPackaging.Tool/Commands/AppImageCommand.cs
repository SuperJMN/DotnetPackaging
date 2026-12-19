using System.CommandLine;
using System.CommandLine.Parsing;
using CSharpFunctionalExtensions;
using DotnetPackaging.AppImage;
using DotnetPackaging.AppImage.Core;
using DotnetPackaging;
using Serilog;
using Zafiro.DivineBytes.System.IO;
using Zafiro.DivineBytes;

namespace DotnetPackaging.Tool.Commands;

public static class AppImageCommand
{
    private static readonly System.IO.Abstractions.FileSystem FileSystem = new();

    public static Command GetCommand()
    {
        var updateInformation = CreateUpdateInformationOption();
        var metadata = new MetadataOptionSet(includePackage: true);
        var commands = CommandFactory.CreateCommand(
            "appimage",
            "AppImage package",
            ".AppImage",
            metadata,
            (directory, output, options, parseResult, logger) => CreateAppImage(directory, output, options, Maybe.From(parseResult.GetValue(updateInformation)), logger),
            "Create a portable AppImage (.AppImage) from a published directory. Use subcommands for AppDir workflows.",
            null,
            null,
            "pack-appimage");
        commands.Root.Add(updateInformation);
        commands.FromDirectory.Add(updateInformation);

        AddAppImageSubcommands(commands.Root, metadata);
        AddFromProjectSubcommand(commands.Root, metadata);
        return commands.Root;
    }

    private static Task CreateAppImage(DirectoryInfo inputDir, FileInfo outputFile, Options options, Maybe<UpdateInformation> updateInformation, ILogger logger)
    {
        logger.Debug("Packaging AppImage from {Directory}", inputDir.FullName);
        var dirInfo = FileSystem.DirectoryInfo.New(inputDir.FullName);
        var container = new DirectoryContainer(dirInfo);
        var root = container.AsRoot();

        var metadata = new AppImagePackagerMetadata();
        metadata.PackageOptions.From(options);
        metadata.AppImageOptions.UpdateInformation = updateInformation;
        var packager = new AppImagePackager();

        return packager.Pack(root, metadata, logger)
            .Bind(source => AppImageOutput.Write(source, outputFile.FullName, metadata.AppImageOptions))
            .WriteResult();
    }

    private static void AddAppImageSubcommands(Command appImageCommand, MetadataOptionSet metadata)
    {
        var binder = metadata.CreateBinder();

        // appimage appdir
        var inputDir = new Option<DirectoryInfo>("--directory") { Description = "The input directory (publish output)", Required = true };
        var outputDir = new Option<DirectoryInfo>("--output-dir") { Description = "Destination directory for the AppDir", Required = true };
        var appDirCmd = new Command("appdir") { Description = "Creates an AppDir from a directory (does not package an .AppImage). For .NET apps, pass the publish directory." };
        appDirCmd.Add(inputDir);
        appDirCmd.Add(outputDir);
        metadata.AddTo(appDirCmd);
        appDirCmd.SetAction(async parseResult =>
        {
            var directory = parseResult.GetValue(inputDir)!;
            var output = parseResult.GetValue(outputDir)!;
            var opts = binder.Bind(parseResult);
            await ExecutionWrapper.ExecuteWithLogging("appimage-appdir", output.FullName, logger => CreateAppDir(directory, output, opts, logger));
        });

        // appimage from-appdir
        var appDirPath = new Option<DirectoryInfo>("--directory") { Description = "The AppDir directory to package", Required = true };
        var outputFile = new Option<FileInfo>("--output") { Description = "Output .AppImage file", Required = true };
        var execRel = new Option<string>("--executable-relative-path") { Description = "Executable inside the AppDir (relative), e.g., usr/bin/MyApp", Required = false };
        var fromAppDirUpdateInformation = CreateUpdateInformationOption();
        var fromAppDirMetadata = new MetadataOptionSet();
        var fromAppDirCmd = new Command("from-appdir") { Description = "Creates an AppImage from an existing AppDir directory." };
        fromAppDirCmd.Add(appDirPath);
        fromAppDirCmd.Add(outputFile);
        fromAppDirCmd.Add(execRel);
        fromAppDirCmd.Add(fromAppDirUpdateInformation);
        // Accepted for compatibility: the AppDir already contains its desktop entry and AppStream metadata
        fromAppDirMetadata.AddTo(fromAppDirCmd);
        fromAppDirCmd.SetAction(async parseResult =>
        {
            var directory = parseResult.GetValue(appDirPath)!;
            var output = parseResult.GetValue(outputFile)!;
            var relativeExec = parseResult.GetValue(execRel);
            var updateInformation = Maybe.From(parseResult.GetValue(fromAppDirUpdateInformation));
            await ExecutionWrapper.ExecuteWithLogging("appimage-from-appdir", output.FullName, logger => CreateAppImageFromAppDir(directory, output, relativeExec, updateInformation, logger));
        });

        appImageCommand.Add(appDirCmd);
        appImageCommand.Add(fromAppDirCmd);
    }

    private static Task CreateAppDir(DirectoryInfo inputDir, DirectoryInfo outputDir, Options options, ILogger logger)
    {
        logger.Debug("Building AppDir from {Directory}", inputDir.FullName);
        var dirInfo = FileSystem.DirectoryInfo.New(inputDir.FullName);
        var container = new DirectoryContainer(dirInfo);
        var root = container.AsRoot();

        var setup = new FromDirectoryOptions();
        setup.From(options);

        return BuildUtils.GetExecutable(root, setup, logger)
            .Bind(exec => BuildUtils.GetArch(setup, exec).Map(arch => (exec, arch)))
            .Bind(async tuple =>
            {
                var metadata = await BuildUtils.CreateMetadata(
                    setup,
                    root,
                    tuple.arch,
                    tuple.exec,
                    setup.IsTerminal.GetValueOrDefault(false),
                    Maybe<string>.None,
                    logger);

                return await new AppImageFactory().BuildAppDir(root, metadata, tuple.exec, new AppImageOptions { Icon = setup.Icon }, logger);
            })
            .Bind(rootDir => rootDir.WriteTo(outputDir.FullName))
            .WriteResult();
    }

    private static Task CreateAppImageFromAppDir(DirectoryInfo appDir, FileInfo outputFile, string? executableRelativePath, Maybe<UpdateInformation> updateInformation, ILogger logger)
    {
        logger.Debug("Packaging AppImage from AppDir {Directory}", appDir.FullName);
        var dirInfo = FileSystem.DirectoryInfo.New(appDir.FullName);
        var container = new DirectoryContainer(dirInfo);
        var root = container.AsRoot();

        var options = new AppImageOptions { UpdateInformation = updateInformation };
        return new AppImageFactory().CreateFromAppDir(root, options, executableRelativePath)
            .Bind(x => x.ToByteSource())
            .Bind(source => AppImageOutput.Write(source, outputFile.FullName, options))
            .WriteResult();
    }

    private static void AddFromProjectSubcommand(Command appImageCommand, MetadataOptionSet metadata)
    {
        var project = new ProjectOptionSet(".AppImage");
        var updateInformation = CreateUpdateInformationOption();

        var fromProject = new Command("from-project") { Description = "Publish a .NET project and build an AppImage from the published output." };
        project.AddTo(fromProject);
        metadata.AddTo(fromProject);
        fromProject.Add(updateInformation);

        var binder = metadata.CreateBinder();

        fromProject.SetAction(async parseResult =>
        {
            var prj = parseResult.GetValue(project.Project)!;
            var cfg = parseResult.GetValue(project.Configuration)!;
            var sf = parseResult.GetValue(project.SingleFile);
            var tr = parseResult.GetValue(project.Trimmed);
            var outFile = parseResult.GetValue(project.Output)!;
            var opt = binder.Bind(parseResult);
            var archVal = parseResult.GetValue(project.Arch);
            var logger = Log.ForContext("command", "appimage-from-project");

            if (archVal == null)
            {
                archVal = ProjectOptionSet.AutoDetectArch(logger);
                if (archVal == null) return;
            }

            var result = await new AppImage.AppImagePackager().PackProject(
                prj.FullName,
                outFile.FullName,
                o =>
                {
                    o.PackageOptions.From(opt);
                    o.AppImageOptions.UpdateInformation = Maybe.From(parseResult.GetValue(updateInformation));
                },
                pub =>
                {
                    pub.SelfContained = true;
                    pub.Configuration = cfg;
                    pub.SingleFile = sf;
                    pub.Trimmed = tr;
                    var ridResult = RidUtils.ResolveLinuxRid(archVal, "appimage");
                    if (ridResult.IsSuccess)
                    {
                        pub.Rid = ridResult.Value;
                        logger.Debug("Using RID: {Rid}", pub.Rid);
                    }
                    else
                    {
                        logger.Error("Failed to resolve RID for architecture {Arch}: {Error}", archVal, ridResult.Error);
                    }
                },
                logger);

            result.WriteResult();
        });

        appImageCommand.Add(fromProject);
    }

    private static Option<UpdateInformation?> CreateUpdateInformationOption()
    {
        return new Option<UpdateInformation?>("--update-information")
        {
            Required = false,
            Description = "Update information to embed in the AppImage, such as 'gh-releases-zsync|owner|repo|latest|MyApp-*-x86_64.AppImage.zsync'. Also writes <output>.zsync beside the AppImage",
            CustomParser = ParseUpdateInformation,
        };
    }

    private static UpdateInformation? ParseUpdateInformation(ArgumentResult result)
    {
        if (result.Tokens.Count == 0)
        {
            return null;
        }

        var parsed = UpdateInformation.Parse(result.Tokens[0].Value);
        if (parsed.IsFailure)
        {
            result.AddError($"Invalid --update-information: {parsed.Error}");
            return null;
        }

        return parsed.Value;
    }
}
