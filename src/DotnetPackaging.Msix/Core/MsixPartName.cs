namespace DotnetPackaging.Msix.Core;

internal static class MsixPartName
{
    private const string ContentTypes = "[Content_Types].xml";

    public static string FromPath(string path)
    {
        // The content types stream is not a part, so its name is literal
        return path == ContentTypes
            ? path
            : string.Join('/', path.Replace('\\', '/').Split('/').Select(Uri.EscapeDataString));
    }
}
