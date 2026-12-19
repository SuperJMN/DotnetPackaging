using System.CommandLine;
using System.CommandLine.Parsing;
using System.IO;
using CSharpFunctionalExtensions;
using DotnetPackaging;
using DotnetPackaging.Dmg;
using DotnetPackaging.Dmg.Verification;
using Serilog;
using Zafiro.DivineBytes;
using Path = System.IO.Path;

namespace DotnetPackaging.Tool.Commands;

public static class DmgCommand
{
    public static Command GetCommand()
    {
        // DMG command (experimental, cross-platform)
        var defaultLayoutOption = new Option<bool>("--with-default-layout")
        {
            Description = "Fill missing Finder layout files with embedded defaults while preserving user-provided DMG adornments"
        };
        defaultLayoutOption.DefaultValueFactory = _ => true;
        var infoPlistOption = CreateInfoPlistOption();

        var commands = CommandFactory.CreateCommand(
            "dmg",
            "macOS disk image",
            ".dmg",
            new MetadataOptionSet(),
            CreateDmg,
            "Create a macOS disk image (.dmg) with a native HFS+ payload wrapped in UDIF (DMG) format.",
            defaultLayoutOption,
            (options, parseResult) => options.InfoPlist = Maybe.From(parseResult.GetValue(infoPlistOption)),
            "pack-dmg");
        commands.Root.Add(infoPlistOption);
        commands.FromDirectory.Add(infoPlistOption);

        AddDmgFromProjectSubcommand(commands.Root);

        // dmg verify subcommand
        var verifyFileOption = new Option<FileInfo>("--file")
        {
            Description = "Path to the .dmg file",
            Required = true
        };
        var verifyCmd = new Command("verify", "Verify that a .dmg file has a macOS-friendly structure (ISO/UDTO or UDIF).")
        {
            verifyFileOption
        };
        verifyCmd.SetAction(async parseResult =>
        {
            var file = parseResult.GetValue(verifyFileOption)!;
            await ExecutionWrapper.ExecuteWithLogging("dmg-verify", file.FullName, async logger =>
            {
                var result = await DmgVerifier.Verify(file.FullName);
                if (result.IsFailure)
                {
                    logger.Error("Verification failed: {Error}", result.Error);
                    Environment.ExitCode = 1;
                }
                else
                {
                    logger.Information("{VerificationResult}", result.Value);
                }
            });
        });
        commands.Root.Add(verifyCmd);

        return commands.Root;
    }

    private static Task CreateDmg(DirectoryInfo inputDir, FileInfo outputFile, Options options, ILogger logger)
    {
        logger.Debug("Packaging DMG artifact from {Directory}", inputDir.FullName);

        var metadata = new DmgPackagerMetadata
        {
            VolumeName = options.Name.Or(Maybe.From(inputDir.Name)),
            ExecutableName = options.ExecutableName,
            IncludeDefaultLayout = options.UseDefaultLayout,
            InfoPlist = options.InfoPlist,
            BundleIdentifier = options.Id,
            BundleVersion = options.Version,
            Vendor = options.Vendor,
            Icon = options.Icon,
            Compress = Maybe.From(true),
            AddApplicationsSymlink = Maybe.From(true)
        };

        var packager = new DmgPackager();
        return packager.PackDirectory(inputDir, metadata, logger)
            .Bind(bytes => bytes.WriteTo(outputFile.FullName))
            .WriteResult();
    }

    private static void AddDmgFromProjectSubcommand(Command dmgCommand)
    {
        var metadata = new MetadataOptionSet();
        var project = new ProjectOptionSet(".dmg", singleFileDefault: true);
        var compress = new Option<bool>("--compress") { Description = "Compress the DMG payload (bzip2/UDZO-like)" };
        compress.DefaultValueFactory = _ => true;
        var defaultLayoutOption = new Option<bool>("--with-default-layout") { Description = "Fill missing Finder layout files with embedded defaults while preserving user-provided DMG adornments" };
        defaultLayoutOption.DefaultValueFactory = _ => true;
        var infoPlistOption = CreateInfoPlistOption();

        var binder = metadata.CreateBinder(defaultLayoutOption);

        var fromProject = new Command("from-project") { Description = "Publish a .NET project and build a .dmg from the published output (.app bundle auto-generated if missing). Experimental." };
        project.AddTo(fromProject);
        metadata.AddTo(fromProject);
        fromProject.Add(compress);
        fromProject.Add(defaultLayoutOption);
        fromProject.Add(infoPlistOption);

        fromProject.SetAction(async parseResult =>
        {
            var prj = parseResult.GetValue(project.Project)!;
            var cfg = parseResult.GetValue(project.Configuration)!;
            var sf = parseResult.GetValue(project.SingleFile);
            var tr = parseResult.GetValue(project.Trimmed);
            var outFile = parseResult.GetValue(project.Output)!;
            var opt = binder.Bind(parseResult);
            var ridVal = parseResult.GetValue(project.Arch);
            var compressVal = parseResult.GetValue(compress);
            var infoPlist = parseResult.GetValue(infoPlistOption);
            var useDefaultLayout = opt.UseDefaultLayout.GetValueOrDefault(true);
            var logger = Log.ForContext("command", "dmg-from-project");

            var ridResult = RidUtils.ResolveMacRid(ridVal, "dmg");
            if (ridResult.IsFailure)
            {
                logger.Error("{Error}", ridResult.Error);
                Environment.ExitCode = 1;
                return;
            }

            var (icon, iconIcns) = await ResolveIcon(opt, prj.Directory!, logger);

            var result = await new Dmg.DmgPackager().PackProject(
                prj.FullName,
                outFile.FullName,
                dmgOpt =>
                {
                    dmgOpt.VolumeName = opt.Name;
                    dmgOpt.ExecutableName = opt.ExecutableName;
                    dmgOpt.Compress = Maybe.From(compressVal);
                    dmgOpt.IncludeDefaultLayout = Maybe.From(useDefaultLayout);
                    dmgOpt.Icon = icon;
                    dmgOpt.IconIcns = iconIcns;
                    dmgOpt.InfoPlist = Maybe.From(infoPlist);
                    dmgOpt.BundleIdentifier = opt.Id;
                    dmgOpt.BundleVersion = opt.Version;
                    dmgOpt.Vendor = opt.Vendor;
                },
                pub =>
                {
                    pub.SelfContained = true;
                    pub.Configuration = cfg;
                    pub.SingleFile = sf;
                    pub.Trimmed = tr;
                    pub.Rid = ridResult.Value;
                },
                logger);

            result.WriteResult();
        });

        dmgCommand.Add(fromProject);
    }

    private static Option<IByteSource?> CreateInfoPlistOption()
    {
        var option = new Option<IByteSource?>("--info-plist")
        {
            Required = false,
            Description = "Path to a custom Info.plist to embed in the generated .app bundle"
        };
        option.CustomParser = ParseInfoPlist;
        return option;
    }

    private static IByteSource? ParseInfoPlist(ArgumentResult result)
    {
        if (result.Tokens.Count == 0)
        {
            return null;
        }

        var path = result.Tokens[0].Value;
        if (!File.Exists(path))
        {
            result.AddError($"Invalid Info.plist '{path}': File not found");
            return null;
        }

        return FileByteSource.OpenRead(path);
    }

    private static async Task<(Maybe<IIcon> Icon, Maybe<IByteSource> IconIcns)> ResolveIcon(Options options, DirectoryInfo projectDirectory, ILogger logger)
    {
        if (options.Icon.HasValue)
        {
            return (Maybe<IIcon>.From(options.Icon.Value), Maybe<IByteSource>.None);
        }

        var candidate = FindIconCandidate(projectDirectory);
        if (candidate == null)
        {
            return (Maybe<IIcon>.None, Maybe<IByteSource>.None);
        }

        if (candidate.EndsWith(".icns", StringComparison.OrdinalIgnoreCase))
        {
            return (Maybe<IIcon>.None, Maybe<IByteSource>.From(FileByteSource.OpenRead(candidate)));
        }

        var iconResult = await DotnetPackaging.Icon.FromByteSource(FileByteSource.OpenRead(candidate));
        if (iconResult.IsFailure)
        {
            logger.Warning("Icon autodiscovery failed for {IconPath}: {Error}", candidate, iconResult.Error);
            return (Maybe<IIcon>.None, Maybe<IByteSource>.None);
        }

        return (Maybe<IIcon>.From(iconResult.Value), Maybe<IByteSource>.None);
    }

    private static string? FindIconCandidate(DirectoryInfo projectDirectory)
    {
        var preferred = new[]
        {
            "icon.icns",
            "app.icns",
            "AppIcon.icns",
            "icon.png",
            "icon-256.png",
            "app.png"
        };

        foreach (var name in preferred)
        {
            var directMatch = Path.Combine(projectDirectory.FullName, name);
            if (File.Exists(directMatch))
            {
                return directMatch;
            }
        }

        var assetsDir = Path.Combine(projectDirectory.FullName, "Assets");
        if (Directory.Exists(assetsDir))
        {
            var assetsIcon = FindIconInDirectory(assetsDir);
            if (assetsIcon != null)
            {
                return assetsIcon;
            }
        }

        var icnsFallback = Directory.EnumerateFiles(projectDirectory.FullName, "*.icns", SearchOption.TopDirectoryOnly).FirstOrDefault();
        if (icnsFallback != null)
        {
            return icnsFallback;
        }

        return Directory.EnumerateFiles(projectDirectory.FullName, "*.png", SearchOption.TopDirectoryOnly).FirstOrDefault();
    }

    private static string? FindIconInDirectory(string directory)
    {
        var preferred = new[]
        {
            "icon.icns",
            "app.icns",
            "AppIcon.icns",
            "icon.png",
            "icon-256.png",
            "app.png"
        };

        foreach (var name in preferred)
        {
            var candidate = Path.Combine(directory, name);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        var icns = Directory.EnumerateFiles(directory, "*.icns", SearchOption.TopDirectoryOnly).FirstOrDefault();
        if (icns != null)
        {
            return icns;
        }

        return Directory.EnumerateFiles(directory, "*.png", SearchOption.TopDirectoryOnly).FirstOrDefault();
    }
}
