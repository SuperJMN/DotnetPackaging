using System.CommandLine;
using System.IO.Abstractions;
using CSharpFunctionalExtensions;
using DotnetPackaging;
using DotnetPackaging.Arch;
using Serilog;
using Zafiro.DivineBytes;
using Zafiro.DivineBytes.System.IO;

namespace DotnetPackaging.Tool.Commands;

public static class ArchCommand
{
    public static Command GetCommand()
    {
        var serviceOptions = new ServiceOptionSet();
        var metadata = new MetadataOptionSet(includePackage: true);
        var commands = CommandFactory.CreateCommand(
            "arch",
            "Arch Linux package",
            ".pkg.tar.zst",
            metadata,
            CreateArch,
            "Create an Arch Linux package suitable for pacman, Arch, and Omarchy.",
            null,
            serviceOptions.Apply,
            "pack-arch");
        serviceOptions.AddTo(commands.Root);
        serviceOptions.AddTo(commands.FromDirectory);
        AddFromProjectSubcommand(commands.Root, metadata, serviceOptions);
        return commands.Root;
    }

    private static Task CreateArch(
        DirectoryInfo inputDir,
        FileInfo outputFile,
        Options options,
        ILogger logger)
    {
        var fs = new FileSystem();
        var container = new DirectoryContainer(new DirectoryInfoWrapper(fs, inputDir)).AsRoot();
        var metadata = new FromDirectoryOptions();
        metadata.From(options);
        return new ArchPackager().Pack(container, metadata, logger)
            .Bind(bytes => bytes.WriteTo(outputFile.FullName))
            .WriteResult();
    }

    private static void AddFromProjectSubcommand(Command command, MetadataOptionSet metadata, ServiceOptionSet serviceOptions)
    {
        var project = new ProjectOptionSet(".pkg.tar.zst");
        var fromProject = new Command("from-project")
        {
            Description = "Publish a .NET project and build an Arch Linux package.",
        };
        project.AddTo(fromProject);
        metadata.AddTo(fromProject);
        serviceOptions.AddTo(fromProject);
        var binder = metadata.CreateBinder();

        fromProject.SetAction(async parseResult =>
        {
            var prj = parseResult.GetValue(project.Project)!;
            var outFile = parseResult.GetValue(project.Output)!;
            var options = binder.Bind(parseResult);
            var architecture = parseResult.GetValue(project.Arch);
            var logger = Log.ForContext("command", "arch-from-project");
            serviceOptions.Apply(options, parseResult);
            if (architecture is null)
                architecture = ProjectOptionSet.AutoDetectArch(logger);
            if (architecture is null) return;

            var result = await new ArchPackager().PackProject(
                prj.FullName,
                outFile.FullName,
                o => o.From(options),
                publish =>
                {
                    publish.SelfContained = true;
                    publish.Configuration = parseResult.GetValue(project.Configuration)!;
                    publish.SingleFile = parseResult.GetValue(project.SingleFile);
                    publish.Trimmed = parseResult.GetValue(project.Trimmed);
                    var rid = RidUtils.ResolveLinuxRid(architecture, "arch");
                    if (rid.IsSuccess)
                    {
                        publish.Rid = rid.Value;
                    }
                    else
                    {
                        logger.Error("{Error}", rid.Error);
                    }
                },
                logger);
            result.WriteResult();
        });
        command.Add(fromProject);
    }
}
