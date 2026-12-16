using Zafiro.Mixins;

namespace DotnetPackaging.AppImage.Metadata;

public class MetadataGenerator
{
    public static string DesktopFileContents(DesktopFile metadata)
    {
        var desktopFileContents = $"""
                                   [Desktop Entry]
                                   Type=Application
                                   Name={metadata.Name}
                                   Exec="{metadata.Exec}"
                                   Terminal={metadata.IsTerminal.ToString().ToLower()}
                                   {metadata.StartupWmClass.Map(s => $"StartupWMClass={s}").GetValueOrDefault("")}
                                   {metadata.Icon.Map(s => $"Icon={s}").GetValueOrDefault("")}
                                   {metadata.Comment.Map(s => $"Comment={s}").GetValueOrDefault("")}
                                   {metadata.Categories.Map(s => $"Categories={s.JoinWith(";")};").GetValueOrDefault("")}
                                   {metadata.Keywords.Map(s => $"Keywords={s.JoinWith(";")};").GetValueOrDefault("")}
                                   {metadata.Version.Map(s => $"X-AppImage-Version={s}").GetValueOrDefault("")}
                                   """;

        // Raw literals take the line endings of the checkout (CRLF on Windows builds)
        return desktopFileContents.ReplaceLineEndings("\n") + "\n";
    }
}
