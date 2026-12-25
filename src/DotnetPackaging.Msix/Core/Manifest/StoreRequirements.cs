using System.Text.RegularExpressions;
using System.Xml.Linq;
using CSharpFunctionalExtensions;

namespace DotnetPackaging.Msix.Core.Manifest;

/// <summary>
/// What the Microsoft Store requires of a manifest and can be checked without Partner Center.
/// </summary>
internal static class StoreRequirements
{
    private const string PartnerCenterHelp =
        "Copy it from Partner Center (https://partner.microsoft.com): your app > Product identity";

    private static readonly Regex ValidName = new(@"\A[A-Za-z0-9.-]{3,50}\z");
    private static readonly AppManifestMetadata Sample = new();

    public static IEnumerable<string> ProblemsOf(XDocument manifest, IContainer files)
    {
        var identity = Elements(manifest, "Identity").FirstOrDefault();
        var properties = Elements(manifest, "Properties").FirstOrDefault();

        return NameProblems(Attribute(identity, "Name"))
            .Concat(PublisherProblems(Attribute(identity, "Publisher")))
            .Concat(VersionProblems(Attribute(identity, "Version")))
            .Concat(DisplayNameProblems(Child(properties, "DisplayName")))
            .Concat(PublisherDisplayNameProblems(Child(properties, "PublisherDisplayName")))
            .Concat(LanguageProblems(manifest))
            .Concat(ExecutableProblems(manifest, files));
    }

    private static IEnumerable<string> NameProblems(string name)
    {
        if (!ValidName.IsMatch(name) || name.StartsWith("com.example.", StringComparison.OrdinalIgnoreCase))
        {
            yield return $"The identity name '{name}' is not one that the Store assigns (--appId). {PartnerCenterHelp} > Package/Identity/Name.";
        }
    }

    private static IEnumerable<string> PublisherProblems(string publisher)
    {
        if (publisher == "" || publisher == Sample.Publisher || publisher == AppManifestMetadata.DevelopmentPublisher)
        {
            yield return $"The publisher '{publisher}' is not your Partner Center identity (--publisher). {PartnerCenterHelp} > Package/Identity/Publisher.";
        }
    }

    private static IEnumerable<string> VersionProblems(string version)
    {
        var isAccepted = version.Split('.').Length == 4
                         && PackageVersion.Parse(version).Map(parsed => parsed is { Major: > 0, Revision: 0 }).GetValueOrDefault(false);
        if (!isAccepted)
        {
            yield return $"The Store does not accept the version '{version}' (--version): it needs four numbers, the first one cannot be 0 and the last one must be 0, such as 1.2.3.0.";
        }
    }

    private static IEnumerable<string> DisplayNameProblems(string displayName)
    {
        if (displayName == "" || displayName == Sample.DisplayName)
        {
            yield return "The display name must be the one you reserved for the app in Partner Center (--application-name).";
        }
    }

    // The publisher of a Store identity is CN=<GUID>, which is not the name that Partner Center expects here
    private static IEnumerable<string> PublisherDisplayNameProblems(string publisherDisplayName)
    {
        if (publisherDisplayName == "" || publisherDisplayName == Sample.PublisherDisplayName || Guid.TryParse(publisherDisplayName, out _))
        {
            yield return $"The publisher display name '{publisherDisplayName}' is not yours (--publisher-display-name). {PartnerCenterHelp} > Package/Properties/PublisherDisplayName.";
        }
    }

    private static IEnumerable<string> LanguageProblems(XDocument manifest)
    {
        if (Elements(manifest, "Resource").Any(resource => Attribute(resource, "Language").Equals("x-generate", StringComparison.OrdinalIgnoreCase)))
        {
            yield return "The manifest declares the language 'x-generate', which Visual Studio replaces when it builds. Declare a real one, such as en-US.";
        }
    }

    private static IEnumerable<string> ExecutableProblems(XDocument manifest, IContainer files)
    {
        return Elements(manifest, "Application")
            .Select(application => Attribute(application, "Executable"))
            .Where(executable => executable != "")
            .Select(executable => MainExecutable.Find(files, executable))
            .Where(found => found.IsFailure)
            .Select(found => found.Error);
    }

    private static IEnumerable<XElement> Elements(XDocument manifest, string name) =>
        manifest.Descendants().Where(element => element.Name.LocalName == name);

    private static string Attribute(XElement? element, string name) => element?.Attribute(name)?.Value ?? "";

    private static string Child(XElement? element, string name) =>
        element?.Elements().FirstOrDefault(child => child.Name.LocalName == name)?.Value ?? "";
}
