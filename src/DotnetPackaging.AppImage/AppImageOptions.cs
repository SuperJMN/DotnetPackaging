using CSharpFunctionalExtensions;

namespace DotnetPackaging.AppImage;

public class AppImageOptions
{
    // Optional icon name override. If None, defaults to the package name
    public Maybe<string> IconNameOverride { get; set; } = Maybe<string>.None;

    /// <summary>
    /// Update information to embed in the runtime's .upd_info section. When set, writing the AppImage to a file also
    /// writes the .zsync file that update tools download, beside it as &lt;output&gt;.zsync.
    /// </summary>
    public Maybe<UpdateInformation> UpdateInformation { get; set; } = Maybe<UpdateInformation>.None;

    // Icon supplied explicitly by the user; it replaces the icons discovered in the application directory
    internal Maybe<IIcon> Icon { get; init; } = Maybe<IIcon>.None;

    // Copies the options callers set. Every copy of the options goes through here, so a new option is not dropped
    internal void CopyTo(AppImageOptions target)
    {
        target.IconNameOverride = IconNameOverride;
        target.UpdateInformation = UpdateInformation;
    }

    internal AppImageOptions WithIcon(Maybe<IIcon> icon)
    {
        var copy = new AppImageOptions { Icon = icon };
        CopyTo(copy);
        return copy;
    }
}
