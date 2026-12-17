using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Reactive.Linq;
using Zafiro.CSharpFunctionalExtensions;
using Zafiro.DivineBytes;
using DivinePath = Zafiro.DivineBytes.Path;

namespace DotnetPackaging;

public static class BuildUtils
{
    public const string DefaultMaintainer = "Unknown Maintainer <unknown@example.com>";
    private const string DefaultPackageName = "app";

    public static async Task<PackageMetadata> CreateMetadata(
        FromDirectoryOptions setup,
        IContainer container,
        Architecture architecture,
        INamedByteSourceWithPath exec,
        bool isTerminal,
        Maybe<string> containerName,
        ILogger? logger = null)
    {
        var log = logger ?? Log.Logger;
        var package = ComputePackageName(setup, exec, log);
        // The icon files under the hicolor theme and the desktop entry's Icon= share this name
        var iconName = package.ToLowerInvariant();
        var iconPlan = IconDiscovery.Discover(container, iconName);
        var label = containerName.GetValueOrDefault("container root");

        var iconFiles = new Dictionary<string, IByteSource>(iconPlan.IconFiles, StringComparer.Ordinal);

        Maybe<IIcon> discoveredIcon = Maybe<IIcon>.None;
        if (iconPlan.Png.HasValue)
        {
            var pngResource = iconPlan.Png.Value;
            log.Information("Found icon in resource {Resource}", RelativePath(pngResource));

            var iconResult = await Icon.FromByteSource(pngResource);
            if (iconResult.IsSuccess)
            {
                discoveredIcon = Maybe<IIcon>.From(iconResult.Value);
            }
            else
            {
                log.Warning("Icon autodetection: unable to load PNG '{Resource}': {Error}", RelativePath(pngResource), iconResult.Error);
            }
        }
        else if (iconPlan.Svg.HasValue)
        {
            log.Information("Found icon in resource {Resource}", RelativePath(iconPlan.Svg.Value));
        }
        else if (setup.Icon.HasNoValue)
        {
            log.Warning("Icon autodetection: Could not find any icon in '{Label}'. Looked for candidates such as icon.svg, icon.png, icon-256.png", label);
        }

        var dirIcon = iconPlan.DirIcon;

        if (setup.Icon.HasValue)
        {
            var rasterIcon = setup.Icon.Value;
            var iconKey = $"usr/share/icons/hicolor/256x256/apps/{iconName}.png";
            IByteSource rasterSource = rasterIcon;
            iconFiles[iconKey] = rasterSource;
            discoveredIcon = Maybe<IIcon>.From(rasterIcon);
            if (dirIcon.HasNoValue)
            {
                dirIcon = Maybe<IByteSource>.From(rasterSource);
            }
        }

        var description = ResolveDescription(setup);
        description.ExecuteNoValue(() => log.Warning(
            "No description supplied for '{Package}': package fields that require one fall back to the application name, and the AppStream metadata, where present, omits <description>. Provide a description to publish complete metadata",
            package));

        var svgIcon = iconPlan.Svg.Map(svg => (IByteSource)svg);
        var icon = discoveredIcon;
        var version = setup.Version.GetValueOrDefault("1.0.0");
        var name = setup.ApplicationInfo.HasValue
            ? ApplicationNameResolver.FromProject(setup.Name, setup.ApplicationInfo, exec.Name)
            : ApplicationNameResolver.FromDirectory(setup.Name, exec.Name);

        var packageMetadata = new PackageMetadata(name, architecture, isTerminal, package, version)
        {
            Architecture = architecture,
            Icon = icon,
            SvgIcon = svgIcon,
            IconFiles = iconFiles,
            InstalledIconName = iconFiles.Count > 0 ? Maybe.From(iconName) : Maybe<string>.None,
            DirIcon = dirIcon,
            Id = setup.Id,
            Name = name,
            Categories = setup.Categories,
            StartupWmClass = ResolveStartupWmClass(setup, exec, isTerminal),
            Comment = setup.Comment,
            Description = description,
            Homepage = setup.Homepage,
            License = setup.License,
            Priority = setup.Priority,
            ScreenshotUrls = setup.ScreenshotUrls,
            Maintainer = ResolveMaintainer(setup),
            Summary = setup.Summary,
            Keywords = setup.Keywords,
            Recommends = setup.Recommends,
            Section = setup.Section,
            Package = package,
            Version = version,
            VcsBrowser = setup.VcsBrowser,
            VcsGit = setup.VcsGit,
            InstalledSize = setup.InstalledSize,
            ModificationTime = setup.ModificationTime.GetValueOrDefault(DateTimeOffset.Now),
            Vendor = setup.Vendor,
            Url = setup.Url,
            Service = setup.Service
        };

        return packageMetadata;
    }

    public static async Task<Result<INamedByteSourceWithPath>> GetExecutable(IContainer container, FromDirectoryOptions setup, ILogger? logger = null)
    {
        var log = logger ?? Log.Logger;

        if (setup.ExecutableName.HasValue)
        {
            var named = await ExecutableLookupByName(container, setup.ExecutableName.Value, log);
            if (named.IsSuccess)
            {
                return named;
            }

            log.Warning("Executable '{ExecName}' not found; falling back to auto-detection: {Error}", setup.ExecutableName.Value, named.Error);
        }

        return await ExecutableLookupWithoutName(container, log);
    }

    public static Task<Result<Architecture>> GetArch(FromDirectoryOptions setup, INamedByteSource exec)
    {
        return setup.Architecture
            .Map(x =>
            {
                if (x == Architecture.All)
                {
                    return Result.Failure<Architecture>("The 'All' architecture is not valid for AppImages since they require an specific AppImage Runtime");
                }

                return Result.Success(x);
            })
            .Or(async () =>
            {
                var architecture = await exec.GetArchitecture();
                return architecture.MapError(err => $"Invalid architecture of file \"{exec.Name}\": {err}");
            })
            .ToResult("Could not determine the architecture")
            .Bind(result => result);
    }

    private static async Task<Result<INamedByteSourceWithPath>> ExecutableLookupByName(IContainer container, string execName, ILogger? logger)
    {
        var log = logger ?? Log.Logger;
        log.Debug("Looking up for executable named '{ExecName}'", execName);

        var resources = container.ResourcesWithPathsRecursive().ToList();
        var result = await Task.FromResult(resources
            .TryFirst(x => string.Equals(x.Name, execName, StringComparison.Ordinal))
            .ToResult($"Could not find executable file '{execName}'"));

        return result.Tap(resource => log.Debug("Executable found successfully at {Path}", RelativePath(resource)));
    }

    private static async Task<Result<INamedByteSourceWithPath>> ExecutableLookupWithoutName(IContainer container, ILogger? logger)
    {
        var log = logger ?? Log.Logger;
        log.Debug("No executable has been specified. Looking up for candidates.");
        var resources = container.ResourcesWithPathsRecursive().ToList();

        var execFiles = await resources
            .ToObservable()
            .Select(resource => Observable.FromAsync(() => resource.IsElf())
                .Map(isElf => new { IsElf = isElf, Resource = resource }))
            .Merge(3)
            .Successes()
            .Where(x => x.IsElf && !x.Resource.Name.EndsWith(".so", StringComparison.OrdinalIgnoreCase) && x.Resource.Name != "createdump")
            .Select(x => x.Resource)
            .ToList();

        var ordered = execFiles
            .OrderBy(r => r.FullPath().RouteFragments.Count())
            .ThenBy(r => r.FullPath().ToString().Length)
            .ToList();

        return ordered
            .TryFirst()
            .ToResult("Could not find any executable file in the container root")
            .Tap(resource => log.Debug("Choosing {Executable}", RelativePath(resource)));
    }

    private static string RelativePath(INamedByteSourceWithPath resource)
    {
        return resource.Path == DivinePath.Empty ? resource.Name : resource.FullPath().ToString();
    }

    private static string ComputePackageName(FromDirectoryOptions setup, INamedByteSourceWithPath exec, ILogger log)
    {
        return setup.Package
            .Map(SanitizeExplicitPackageName)
            .GetValueOrDefault(() => DeriveDefaultPackageNameOrFallback(
                setup.Name.GetValueOrDefault(DesktopHostNames.StripSuffix(exec.Name)),
                log));
    }

    private static string DeriveDefaultPackageNameOrFallback(string source, ILogger log)
    {
        return DeriveDefaultPackageName(source)
            .TapNoValue(() => log.Warning(
                "Could not derive a package name from '{Source}': falling back to '{FallbackPackage}'. Set an explicit package name (WithPackage) to override it",
                source,
                DefaultPackageName))
            .GetValueOrDefault(DefaultPackageName);
    }

    private static Maybe<string> DeriveDefaultPackageName(string value)
    {
        var withoutDiacritics = RemoveDiacritics(value);
        var split = SplitCamelCase(withoutDiacritics).ToLowerInvariant();
        var normalized = Regex.Replace(split, @"[^a-z0-9+]+", "-", RegexOptions.CultureInvariant);
        var trimmed = normalized.TrimStart('-', '+').TrimEnd('-');
        return string.IsNullOrEmpty(trimmed) ? Maybe<string>.None : Maybe.From(trimmed);
    }

    private static string RemoveDiacritics(string value)
    {
        var normalized = value.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(normalized.Length);
        Span<char> buffer = stackalloc char[2];
        foreach (var rune in normalized.EnumerateRunes())
        {
            var category = Rune.GetUnicodeCategory(rune);
            if (category is not (UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark))
            {
                builder.Append(buffer[..rune.EncodeToUtf16(buffer)]);
            }
        }

        return builder.ToString();
    }

    private static string SplitCamelCase(string value)
    {
        return Regex.Replace(value, @"(?<=[a-z0-9])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])", "-", RegexOptions.CultureInvariant);
    }

    private static Maybe<string> ResolveStartupWmClass(FromDirectoryOptions setup, INamedByteSource exec, bool isTerminal)
    {
        if (setup.StartupWmClass.HasValue)
        {
            return setup.StartupWmClass;
        }

        return isTerminal ? Maybe<string>.None : Maybe.From(exec.Name);
    }

    private static string SanitizeExplicitPackageName(string value)
    {
        var lowered = value.Trim().ToLowerInvariant();
        var replaced = Regex.Replace(lowered, @"[_\s]+", "-");
        var cleaned = Regex.Replace(replaced, @"[^a-z0-9.+-]", string.Empty);
        if (string.IsNullOrWhiteSpace(cleaned))
        {
            cleaned = DefaultPackageName;
        }

        return cleaned;
    }

    private static Maybe<string> ResolveMaintainer(FromDirectoryOptions setup)
    {
        if (setup.Maintainer.HasValue)
        {
            return setup.Maintainer;
        }

        return Maybe.From(DefaultMaintainer);
    }

    // No placeholder text: formats that require a description choose their own fallback (usually the application name)
    private static Maybe<string> ResolveDescription(FromDirectoryOptions setup)
    {
        return setup.Description
            .Or(setup.Comment)
            .Or(setup.Summary);
    }
}
