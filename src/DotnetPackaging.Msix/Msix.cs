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

internal class Msix
{
    private const string ManifestFileName = "AppxManifest.xml";

    public static Result<IByteSource> FromDirectory(IContainer container, Maybe<MsixSigningContext> signing, Maybe<ILogger> logger)
    {
        return container.Resources.Any(resource => string.Equals(resource.Name, ManifestFileName, StringComparison.OrdinalIgnoreCase))
            ? Pack(container, signing, logger)
            : Result.Failure<IByteSource>($"There is no {ManifestFileName} in the directory, and Windows cannot install a package without one. Provide the manifest metadata to generate it.");
    }

    private static Result<IByteSource> Pack(IContainer container, Maybe<MsixSigningContext> signing, Maybe<ILogger> logger)
    {
        return new Core.MsixPackager(signing, logger).Pack(container);
    }

    public static Result<IByteSource> FromDirectoryAndMetadata(
        IContainer container,
        AppManifestMetadata metadata,
        Maybe<byte[]> sourceIcon,
        Maybe<MsixSigningContext> signing,
        Maybe<ILogger> logger)
    {
        var generateAppManifest = AppManifestGenerator.GenerateAppManifest(metadata);
        var appxManifest = new Zafiro.DivineBytes.Resource(ManifestFileName, ByteSource.FromString(generateAppManifest));
        var extraResources = new List<INamedByteSource> { appxManifest };

        var assetsResult = sourceIcon.HasValue
            ? MsixAssetGenerator.Generate(sourceIcon.Value)
            : MissingAssets(container, logger);
        if (assetsResult.IsFailure)
            return Result.Failure<IByteSource>($"Failed to generate visual assets: {assetsResult.Error}");

        foreach (var (path, data) in assetsResult.Value)
        {
            extraResources.Add(new Zafiro.DivineBytes.Resource(path.Replace('\\', '/'), ByteSource.FromBytes(data)));
        }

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

        var finalContainer = new RootContainer(
            dedupedOriginalResources.Concat(extraResources),
            filteredSubcontainers);

        return Pack(finalContainer, signing, logger);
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
