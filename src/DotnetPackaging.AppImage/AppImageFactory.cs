using System.Collections.Generic;
using System.Linq;
using System.Reactive.Linq;
using CSharpFunctionalExtensions;
using DotnetPackaging.AppImage.Core;
using DotnetPackaging.AppImage.Metadata;
using DotnetPackaging;
using Serilog;
using Zafiro.DivineBytes;
using Zafiro.DivineBytes.Unix;

namespace DotnetPackaging.AppImage;

internal class AppImageFactory
{
    private static readonly IEnumerable<string> DefaultCategories = ["Utility"];

    private readonly IRuntimeProvider runtimeProvider;

    public AppImageFactory(IRuntimeProvider? runtimeProvider = null)
    {
        this.runtimeProvider = runtimeProvider ?? new DefaultRuntimeProvider();
    }

    public async Task<Result<AppImageContainer>> Create(
        IContainer applicationRoot,
        PackageMetadata packageMetadata,
        AppImageOptions? options = null,
        ILogger? logger = null)
    {
        var effectiveOptions = options ?? new AppImageOptions();

        var executableResource = await GetExecutable(applicationRoot);
        if (executableResource.IsFailure)
        {
            return Result.Failure<AppImageContainer>(executableResource.Error);
        }

        var architecture = await executableResource.Value.GetArchitecture();
        if (architecture.IsFailure)
        {
            return Result.Failure<AppImageContainer>(architecture.Error);
        }

        var executable = new Executable
        {
            Resource = executableResource.Value,
            Architecture = architecture.Value,
        };

        var planResult = await BuildPlanInternal(applicationRoot, packageMetadata, executable.Resource, effectiveOptions, logger ?? Log.Logger);
        if (planResult.IsFailure)
        {
            return Result.Failure<AppImageContainer>(planResult.Error);
        }

        var rootContainer = planResult.Value.ToRootContainer();

        var runtimeResult = await runtimeProvider.Create(executable.Architecture);
        if (runtimeResult.IsFailure)
        {
            return Result.Failure<AppImageContainer>(runtimeResult.Error);
        }

        var unixDirectory = Result.Try(() => rootContainer.ToUnixDirectory(new MetadataResolver(executable)));
        if (unixDirectory.IsFailure)
        {
            return Result.Failure<AppImageContainer>(unixDirectory.Error);
        }

        return Result.Success(new AppImageContainer(runtimeResult.Value, unixDirectory.Value));
    }

    internal async Task<Result<AppImageContainer>> Create(
        IContainer applicationRoot,
        PackageMetadata packageMetadata,
        INamedByteSourceWithPath executable,
        Architecture architecture,
        AppImageOptions? options = null,
        ILogger? logger = null)
    {
        var effectiveOptions = options ?? new AppImageOptions();
        var planResult = await BuildPlanInternal(applicationRoot, packageMetadata, executable, effectiveOptions, logger ?? Log.Logger);
        if (planResult.IsFailure)
        {
            return Result.Failure<AppImageContainer>(planResult.Error);
        }

        var rootContainer = planResult.Value.ToRootContainer();

        var runtimeResult = await runtimeProvider.Create(architecture);
        if (runtimeResult.IsFailure)
        {
            return Result.Failure<AppImageContainer>(runtimeResult.Error);
        }

        var executableInfo = new Executable
        {
            Resource = executable,
            Architecture = architecture
        };

        var unixDirectory = Result.Try(() => rootContainer.ToUnixDirectory(new MetadataResolver(executableInfo)));
        if (unixDirectory.IsFailure)
        {
            return Result.Failure<AppImageContainer>(unixDirectory.Error);
        }

        return Result.Success(new AppImageContainer(runtimeResult.Value, unixDirectory.Value));
    }

    // Build an AppDir container from a raw application directory
    public async Task<Result<IContainer>> BuildAppDir(
        IContainer applicationRoot,
        PackageMetadata packageMetadata,
        AppImageOptions? options = null,
        ILogger? logger = null)
    {
        var effectiveOptions = options ?? new AppImageOptions();
        var planResult = await BuildPlan(applicationRoot, packageMetadata, effectiveOptions, logger);
        if (planResult.IsFailure)
        {
            return Result.Failure<IContainer>(planResult.Error);
        }

        return Result.Success((IContainer)planResult.Value.ToRootContainer());
    }

    public async Task<Result<AppImageBuildPlan>> BuildPlan(
        IContainer applicationRoot,
        PackageMetadata packageMetadata,
        AppImageOptions? options = null,
        ILogger? logger = null)
    {
        var effectiveOptions = options ?? new AppImageOptions();
        var executableResult = await GetExecutable(applicationRoot);
        if (executableResult.IsFailure)
        {
            return Result.Failure<AppImageBuildPlan>(executableResult.Error);
        }

        return await BuildPlanInternal(applicationRoot, packageMetadata, executableResult.Value, effectiveOptions, logger ?? Log.Logger);
    }

    // New: create directly from an AppDir-shaped container (no file synthesis, no icon heuristics)
    public Task<Result<AppImageContainer>> CreateFromAppDir(
        IContainer appDir,
        string? executableRelativePath = null,
        Architecture? architectureOverride = null)
    {
        var execResult = from exec in GetExecutableFromAppDir(appDir, executableRelativePath)
                         from arch in architectureOverride != null
                             ? Task.FromResult(Result.Success(architectureOverride))
                             : exec.GetArchitecture()
                         select new Executable
                         {
                             Resource = exec,
                             Architecture = arch,
                         };

        return execResult.Bind(executable =>
        {
            // Use the appDir container as-is; assume it already contains AppRun, .desktop, icons, etc.
            var appImage = from rt in runtimeProvider.Create(executable.Architecture)
                             from unixDir in Result.Try(() => appDir.ToUnixDirectory(new MetadataResolver(executable)))
                             select new AppImageContainer(rt, unixDir);
            return appImage;
        });
    }

    private static Task<Result<AppImageBuildPlan>> BuildPlanInternal(
        IContainer applicationRoot,
        PackageMetadata packageMetadata,
        INamedByteSource executable,
        AppImageOptions options,
        ILogger logger)
    {
        var executableName = executable.Name;
        var execTargetPath = $"/usr/bin/{executableName}";
        var iconName = options.IconNameOverride.GetValueOrDefault(packageMetadata.Package);

        WarnIfNotReverseDns(packageMetadata.ComponentId, logger);

        var desktopFile = new DesktopFile
        {
            Name = packageMetadata.Name,
            Exec = execTargetPath,
            IsTerminal = packageMetadata.IsTerminal,
            StartupWmClass = packageMetadata.StartupWmClass,
            // Icon= must name the icon placed at the AppDir root, including when the icon name is overridden
            Icon = Maybe.From(iconName),
            Comment = packageMetadata.Comment.Or(packageMetadata.Description).Or(packageMetadata.Summary),
            Categories = ResolveCategories(packageMetadata, logger),
            Keywords = packageMetadata.Keywords,
            Version = packageMetadata.Version
        };

        var appRunContent = Utf8ByteSource($"#!/bin/bash\nexec \"$APPDIR/usr/bin/{executableName}\" \"$@\"");
        var desktopContent = Utf8ByteSource(MetadataGenerator.DesktopFileContents(desktopFile));
        var metainfoContent = Utf8ByteSource(TextTemplates.AppStream(packageMetadata));

        var namedByteSourceWithPaths = applicationRoot.ResourcesWithPathsRecursive().ToList();

        var applicationFiles = namedByteSourceWithPaths
            .ToDictionary(
                file => $"usr/bin/{file.FullPath()}", IByteSource (file) => file,
                StringComparer.Ordinal);

        var files = new Dictionary<string, IByteSource>(StringComparer.Ordinal)
        {
            ["AppRun"] = appRunContent,
            [packageMetadata.DesktopFileName] = desktopContent,
            // AppStream validators look up the launchable desktop entry here
            [$"usr/share/applications/{packageMetadata.DesktopFileName}"] = desktopContent,
            [$"usr/share/metainfo/{packageMetadata.MetainfoFileName}"] = metainfoContent,
        };

        foreach (var appFile in applicationFiles)
        {
            files[appFile.Key] = appFile.Value;
        }

        var iconPlan = ResolveIcons(applicationRoot, iconName, options.Icon);

        if (iconPlan.IconFiles.Count == 0)
        {
            logger.Warning(
                "No icon found for the AppImage: '{DesktopFile}' declares Icon={IconName}, but no matching .png or .svg icon can be placed at the AppDir root. The AppImage will lack an icon for desktop integration and will not pass AppImage catalog checks. Provide an icon explicitly or add icon.png/icon.svg to the application directory",
                packageMetadata.DesktopFileName,
                iconName);
        }

        foreach (var icon in iconPlan.IconFiles)
        {
            if (!files.ContainsKey(icon.Key))
            {
                files[icon.Key] = icon.Value;
            }
        }

        if (iconPlan.DirIcon.HasValue && !files.ContainsKey(".DirIcon"))
        {
            files[".DirIcon"] = iconPlan.DirIcon.Value;
        }

        if (!files.ContainsKey(".DirIcon"))
        {
            var pngIcon = files
                .FirstOrDefault(pair => pair.Key.StartsWith("usr/share/icons/", StringComparison.OrdinalIgnoreCase)
                                        && pair.Key.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                .Value;

            if (pngIcon is not null)
            {
                files[".DirIcon"] = pngIcon;
            }
        }

        var planResult = files.ToRootContainer()
            .Map(root => new AppImageBuildPlan(
                executableName,
                execTargetPath,
                iconName,
                packageMetadata,
                root));

        return Task.FromResult(planResult);
    }

    // AppImage catalogs require exactly one Categories key; Utility is the most neutral main category
    private static Maybe<IEnumerable<string>> ResolveCategories(PackageMetadata packageMetadata, ILogger logger)
    {
        packageMetadata.Categories.ExecuteNoValue(() => logger.Warning(
            "No categories supplied for the AppImage '{AppName}': the desktop entry declares Categories=Utility. Provide a main category to place the application correctly in application menus",
            packageMetadata.Name));

        return Maybe.From(packageMetadata.Categories
            .Map(categories => categories.AdditionalCategories.Select(category => category.ToString()).Prepend(categories.Main.ToString()))
            .GetValueOrDefault(DefaultCategories));
    }

    // AppStream requires desktop application ids in reverse-DNS form (at least three segments, lowercase domain)
    private static void WarnIfNotReverseDns(string appId, ILogger logger)
    {
        var segments = appId.Split('.');
        var isReverseDns = segments.Length >= 3
                           && segments.All(segment => segment.Length > 0)
                           && segments.Take(2).All(segment => segment == segment.ToLowerInvariant());

        if (!isReverseDns)
        {
            logger.Warning(
                "The AppImage application id '{AppId}' is not a reverse-DNS name such as io.github.owner.app: AppStream validators (appstreamcli validate) and AppImage catalogs reject it. Provide an application id (for example, the ApplicationId MSBuild property or --appId)",
                appId);
        }
    }

    // The icon named by the desktop entry's Icon= key must also sit at the AppDir root (AppImage specification)
    private static IconSet ResolveIcons(IContainer applicationRoot, string iconName, Maybe<IIcon> explicitIcon)
    {
        return explicitIcon
            .Map(icon => new IconSet(
                new Dictionary<string, IByteSource>(StringComparer.Ordinal)
                {
                    [$"usr/share/icons/hicolor/256x256/apps/{iconName}.png"] = icon,
                    [$"{iconName}.png"] = icon,
                },
                Maybe<IByteSource>.From(icon)))
            .GetValueOrDefault(() =>
            {
                var discovered = IconDiscovery.Discover(applicationRoot, iconName);
                var iconFiles = new Dictionary<string, IByteSource>(discovered.IconFiles, StringComparer.Ordinal);
                discovered.Png.Execute(png => iconFiles[$"{iconName}.png"] = png);
                discovered.Svg.Execute(svg => iconFiles[$"{iconName}.svg"] = svg);
                return new IconSet(iconFiles, discovered.DirIcon);
            });
    }

    private sealed record IconSet(IReadOnlyDictionary<string, IByteSource> IconFiles, Maybe<IByteSource> DirIcon);

    private static IByteSource Utf8ByteSource(string value)
    {
        return ByteSource.FromString(value);
    }

    private static async Task<Result<INamedByteSourceWithPath>> GetExecutableFromAppDir(IContainer appDir, string? executableRelativePath)
    {
        if (!string.IsNullOrWhiteSpace(executableRelativePath))
        {
            var normalizedTarget = executableRelativePath.Replace('\\', '/');
            var found = appDir.ResourcesWithPathsRecursive()
                .FirstOrDefault(s => ((INamedWithPath)s).FullPath().ToString().Replace('\\', '/')
                    .Equals(normalizedTarget, StringComparison.OrdinalIgnoreCase));
            return found is not null
                ? Result.Success(found)
                : Result.Failure<INamedByteSourceWithPath>($"Executable '{executableRelativePath}' not found in AppDir");
        }

        // Default: pick first ELF under usr/bin, else first ELF anywhere
        var all = appDir.ResourcesWithPathsRecursive().ToList();
        var underUsrBin = all.Where(s => ((INamedWithPath)s).FullPath().ToString().Replace('\\', '/').StartsWith("usr/bin/", StringComparison.OrdinalIgnoreCase));

        foreach (var s in underUsrBin.Concat(all))
        {
            var elfCheck = await s.IsElf();
            if (elfCheck.IsSuccess && elfCheck.Value)
            {
                return Result.Success(s);
            }
        }

        return Result.Failure<INamedByteSourceWithPath>("No ELF executable found in the AppDir (looked under usr/bin and then anywhere)");
    }

    private static Task<Result<INamedByteSource>> GetExecutable(IContainer applicationRoot)
    {
        return applicationRoot.Resources
            .Where(source => source.Name != "createdump" && !source.Name.EndsWith(".so"))
            .TryFirstResult(async source => await source.IsElf())
            .ToResult("No ELF executable found in the application root directory");
    }
}

internal class Executable
{
    public INamedByteSource Resource { get; set; }
    public Architecture Architecture { get; set; }
}
