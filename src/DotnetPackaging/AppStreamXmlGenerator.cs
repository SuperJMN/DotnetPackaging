using System.Xml.Linq;

namespace DotnetPackaging;

/// <summary>
/// Generates the AppStream metainfo of a desktop application, for every format that ships it.
/// Optional elements are omitted when their value was not supplied.
/// </summary>
public static class AppStreamXmlGenerator
{
    public static XElement GenerateXml(PackageMetadata options) => GenerateXml(options, Log.Logger);

    internal static XElement GenerateXml(PackageMetadata options, ILogger logger)
    {
        return new XElement("component",
            new XAttribute("type", "desktop-application"),
            new XElement("id", options.ComponentId),
            new XElement("metadata_license", "CC0-1.0"),
            Optional(options.License, license => new XElement("project_license", license)),
            new XElement("name", options.Name),
            // summary is required by AppStream
            new XElement("summary", options.Summary.Or(options.Comment).GetValueOrDefault(options.Name)),
            Optional(options.Description, description => new XElement("description", new XElement("p", description))),
            new XElement("launchable", new XAttribute("type", "desktop-id"), options.DesktopFileName),
            Optional(options.Homepage, homepage => new XElement("url", new XAttribute("type", "homepage"), homepage.OriginalString)),
            Optional(options.Vendor, vendor => new XElement("developer_name", vendor)),
            Optional(options.ScreenshotUrls.Map(urls => urls.ToList()).Where(urls => urls.Count > 0), urls => Screenshots(urls, logger)),
            new XElement("provides", new XElement("id", options.DesktopFileName)));
    }

    // XElement ignores null content
    private static XElement? Optional<T>(Maybe<T> value, Func<T, XElement> toElement)
    {
        return value.Map(toElement).GetValueOrDefault();
    }

    // AppStream requires exactly one default screenshot
    private static XElement Screenshots(List<Uri> urls, ILogger logger)
    {
        foreach (var url in urls.Where(url => !url.IsAbsoluteUri || url.Scheme != Uri.UriSchemeHttps))
            logger.Warning("AppStream screenshot '{Url}' should use an absolute HTTPS URL", url.OriginalString);

        return new XElement("screenshots",
            urls.Select((url, index) => new XElement("screenshot",
                index == 0 ? new XAttribute("type", "default") : null,
                // Uri.ToString() would unescape the URL
                new XElement("image", url.OriginalString))));
    }
}
