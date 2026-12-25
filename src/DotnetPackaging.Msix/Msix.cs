using System.Text;
using System.Xml;
using System.Xml.Linq;
using CSharpFunctionalExtensions;
using DotnetPackaging.Msix.Core;
using DotnetPackaging.Msix.Core.Assets;
using DotnetPackaging.Msix.Core.Manifest;
using DotnetPackaging.Msix.Core.Signing;
using File = System.IO.File;

namespace DotnetPackaging.Msix;

/// <summary>
/// The files of a package, its manifest among them.
/// </summary>
internal sealed record Msix(IContainer Files, XDocument Manifest, bool HasPlaceholders)
{
    private const string ManifestFileName = "AppxManifest.xml";

    /// <summary>
    /// Uses the manifest in the container or, when there is none, generates it from the metadata.
    /// </summary>
    public static Task<Result<Msix>> Create(IContainer container, Maybe<AppManifestMetadata> metadata, Maybe<byte[]> sourceIcon, Maybe<ILogger> logger)
    {
        return container.Resources
            .TryFirst(resource => string.Equals(resource.Name, ManifestFileName, StringComparison.OrdinalIgnoreCase))
            .Match(
                manifest => WithOwnManifest(container, manifest, metadata, sourceIcon, logger),
                () => metadata
                    .ToResult($"There is no {ManifestFileName} in the directory, and Windows cannot install a package without one. Provide the manifest metadata to generate it.")
                    .Bind(value => WithGeneratedManifest(container, value, sourceIcon, logger)));
    }

    public Maybe<string> Publisher => Maybe.From(Manifest.Root!.Elements()
        .FirstOrDefault(element => element.Name.LocalName == "Identity")?.Attribute("Publisher")?.Value!);

    /// <summary>
    /// Fails with everything that the Microsoft Store would reject.
    /// </summary>
    public Result<Msix> EnsureReadyForStore()
    {
        var problems = StoreRequirements.ProblemsOf(Manifest, Files)
            .Concat(HasPlaceholders ? ["The package has plain placeholders instead of the images of the app. Provide its icon (--icon)."] : Array.Empty<string>())
            .ToList();

        return Result.SuccessIf(problems.Count == 0, this,
            $"The package is not ready for the Microsoft Store:{string.Concat(problems.Select(problem => $"\n  - {problem}"))}");
    }

    public Result<IByteSource> Pack(Maybe<MsixSigningContext> signing, Maybe<ILogger> logger)
    {
        return new Core.MsixPackager(signing, logger).Pack(Files);
    }

    private static Task<Result<Msix>> WithOwnManifest(
        IContainer container,
        INamedByteSource manifest,
        Maybe<AppManifestMetadata> metadata,
        Maybe<byte[]> sourceIcon,
        Maybe<ILogger> logger)
    {
        if (metadata.HasValue)
        {
            logger.Execute(log => log.Warning("The directory has its own {Manifest}, so it is used as it is and the options that describe the manifest have no effect", manifest.Name));
        }

        var assets = sourceIcon.Match(MsixAssetGenerator.Generate, () => Result.Success(NoAssets));

        return manifest.ReadAll()
            .Bind(content => Result.Try(() => XDocument.Load(new MemoryStream(content)), exception => $"{manifest.Name} is not valid XML: {exception.Message}"))
            .Bind(document => assets.Map(images => new Msix(Merge(container, Images(images)), document, false)));
    }

    private static Task<Result<Msix>> WithGeneratedManifest(
        IContainer container,
        AppManifestMetadata metadata,
        Maybe<byte[]> sourceIcon,
        Maybe<ILogger> logger)
    {
        var assets = sourceIcon.HasValue
            ? MsixAssetGenerator.Generate(sourceIcon.Value)
            : MissingAssets(container, logger);

        return
            from executable in MainExecutable.Find(container, Maybe.From(metadata.Executable!))
            from version in PackageVersion.Parse(metadata.Version)
            from architecture in Maybe.From(metadata.ProcessorArchitecture!).Match(
                given => Task.FromResult(Result.Success(given)),
                () => MainExecutable.ArchitectureOf(executable))
            from images in assets.MapError(error => $"Failed to generate visual assets: {error}")
            let manifest = AppManifestGenerator.GenerateAppManifest(metadata.With(MainExecutable.PathOf(executable), architecture, version))
            let manifestFile = new Zafiro.DivineBytes.Resource(ManifestFileName, ByteSource.FromString(manifest))
            select new Msix(
                Merge(container, Images(images).Prepend(manifestFile).ToList()),
                XDocument.Parse(manifest),
                sourceIcon.HasNoValue && images.Count > 0);
    }

    private static IReadOnlyDictionary<string, byte[]> NoAssets => new Dictionary<string, byte[]>();

    private static IReadOnlyList<INamedByteSource> Images(IReadOnlyDictionary<string, byte[]> assets)
    {
        return assets
            .Select(asset => new Zafiro.DivineBytes.Resource(asset.Key.Replace('\\', '/'), ByteSource.FromBytes(asset.Value)))
            .ToList<INamedByteSource>();
    }

    private static IContainer Merge(IContainer container, IReadOnlyList<INamedByteSource> extraResources)
    {
        var generatedPaths = new HashSet<string>(
            extraResources.Select(r => r.Name),
            StringComparer.OrdinalIgnoreCase);

        var dedupedOriginalResources = container.Resources
            .Where(r => !generatedPaths.Contains(r.Name));

        // Build conflict map: subcontainer name → resource names to exclude
        var conflictsByContainer = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in generatedPaths)
        {
            var separatorIndex = path.IndexOf('/');
            if (separatorIndex > 0 && separatorIndex < path.Length - 1)
            {
                var containerName = path[..separatorIndex];
                var resourceName = path[(separatorIndex + 1)..];
                if (!conflictsByContainer.TryGetValue(containerName, out var set))
                {
                    set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    conflictsByContainer[containerName] = set;
                }
                set.Add(resourceName);
            }
        }

        var filteredSubcontainers = container.Subcontainers.Select(sc =>
            conflictsByContainer.TryGetValue(sc.Name, out var excludeNames)
                ? (INamedContainer)new FilteredNamedContainer(sc, excludeNames)
                : sc);

        return new RootContainer(
            dedupedOriginalResources.Concat(extraResources),
            filteredSubcontainers);
    }

    /// <summary>
    /// Placeholders for the images the generated manifest names and the container lacks: Windows rejects a
    /// package whose manifest names a missing file.
    /// </summary>
    private static Result<IReadOnlyDictionary<string, byte[]>> MissingAssets(IContainer container, Maybe<ILogger> logger)
    {
        var existing = container.ResourcesWithPathsRecursive()
            .Select(file => file.FullPath().ToString().Replace('/', '\\'))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        return MsixAssetGenerator.GeneratePlaceholders()
            .Map(assets => (IReadOnlyDictionary<string, byte[]>)assets
                .Where(asset => !existing.Contains(asset.Key))
                .ToDictionary(asset => asset.Key, asset => asset.Value, StringComparer.OrdinalIgnoreCase))
            .Tap(missing => logger.Execute(log =>
            {
                if (missing.Count > 0)
                {
                    log.Warning("No icon was given for the MSIX, so these images are plain placeholders: {Assets}", string.Join(", ", missing.Keys));
                }
            }));
    }

    private sealed class FilteredNamedContainer(INamedContainer inner, HashSet<string> excludeNames) : INamedContainer
    {
        public string Name => inner.Name;
        public IEnumerable<INamedByteSource> Resources => inner.Resources.Where(r => !excludeNames.Contains(r.Name));
        public IEnumerable<INamedContainer> Subcontainers => inner.Subcontainers;
    }
}
