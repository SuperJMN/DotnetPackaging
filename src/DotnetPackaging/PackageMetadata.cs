using Zafiro.DivineBytes;

namespace DotnetPackaging;

public record PackageMetadata
{
    public PackageMetadata(string name, Architecture architecture, bool isTerminal, string package, string version)
    {
        if (string.IsNullOrEmpty(name))
        {
            throw new ArgumentNullException(nameof(name), "El nombre no puede ser nulo o vacío");
        }
        if (string.IsNullOrEmpty(package))
        {
            throw new ArgumentNullException(nameof(package), "El paquete no puede ser nulo o vacío");
        }
        if (string.IsNullOrEmpty(version))
        {
            throw new ArgumentNullException(nameof(version), "La versión no puede ser nula o vacía");
        }

        IsTerminal = isTerminal;
        Architecture = architecture ?? throw new ArgumentNullException(nameof(architecture));
        Name = name;
        Package = package ?? throw new ArgumentNullException(nameof(package));
        Version = version ?? throw new ArgumentNullException(nameof(version));
    }

    /// <summary>
    /// Application Name, like "Power Statistics" or "Avalonia Syncer"
    /// </summary>
    public required string Name { get; init; }
    public required Architecture Architecture { get; init; }
    /// <summary>
    /// Package name like "PowerStatistics", usually commandline friendly. Will be used for icon names, executable names...
    /// </summary>
    public required string Package { get; init; }

    public bool IsTerminal { get; }
    public required string Version { get; init; }
    public Maybe<string> StartupWmClass { get; init; } = Maybe<string>.None;
    public Maybe<IEnumerable<string>> Keywords { get; init; } = Maybe<IEnumerable<string>>.None;
    public Maybe<string> Comment { get; init; } = Maybe<string>.None;
    public Maybe<Categories> Categories { get; init; } = Maybe<Categories>.None;
    public Maybe<IIcon> Icon { get; init; } = Maybe<IIcon>.None;
    public Maybe<IByteSource> SvgIcon { get; init; } = Maybe<IByteSource>.None;
    public IReadOnlyDictionary<string, IByteSource> IconFiles { get; init; } = new Dictionary<string, IByteSource>();
    public Maybe<IByteSource> DirIcon { get; init; } = Maybe<IByteSource>.None;
    public Maybe<IEnumerable<Uri>> ScreenshotUrls { get; init; } = Maybe<IEnumerable<Uri>>.None;
    public Maybe<string> Summary { get; init; } = Maybe<string>.None;
    public Maybe<string> License { get; init; } = Maybe<string>.None;
    public Maybe<string> Vendor { get; init; } = Maybe<string>.None;
    public Maybe<Uri> Url { get; init; } = Maybe<Uri>.None;


    /// <summary>
    /// Identifier to univocally represent your application, like "org.gnome.gnome-power-statistics". Like a package full name.
    /// </summary>
    public Maybe<string> Id { get; init; } = Maybe<string>.None;

    /// <summary>
    /// AppStream component id: the application id or, when none was supplied, one derived from the package name.
    /// AppStream requires the desktop entry and the metainfo file to be named after it.
    /// </summary>
    public string ComponentId => Id.GetValueOrDefault($"com.{Package.ToLowerInvariant()}");
    public string DesktopFileName => $"{ComponentId}.desktop";
    public string MetainfoFileName => $"{ComponentId}.metainfo.xml";

    /// <summary>
    /// Name of the icon that the package installs under the hicolor theme, when it ships icon files.
    /// </summary>
    public Maybe<string> InstalledIconName => IconFiles.Any() ? Maybe.From(Package.ToLowerInvariant()) : Maybe<string>.None;

    public Maybe<string> Section { get; init; } = Maybe<string>.None;
    public Maybe<string> Priority { get; init; } = Maybe<string>.None;
    public Maybe<string> Maintainer { get; init; } = Maybe<string>.None;
    public Maybe<string> Description { get; init; } = Maybe<string>.None;
    public Maybe<Uri> Homepage { get; init; } = Maybe<Uri>.None;
    public Maybe<string> Recommends { get; init; } = Maybe<string>.None;
    public Maybe<string> VcsGit { get; init; } = Maybe<string>.None;
    public Maybe<string> VcsBrowser { get; init; } = Maybe<string>.None;
    public Maybe<long> InstalledSize { get; init; } = Maybe<long>.None;
    public required DateTimeOffset ModificationTime { get; init; }
    public Maybe<ServiceDefinition> Service { get; init; } = Maybe<ServiceDefinition>.None;
}
