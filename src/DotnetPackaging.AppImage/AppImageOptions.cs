using CSharpFunctionalExtensions;

namespace DotnetPackaging.AppImage;

public class AppImageOptions
{
    // Optional icon name override. If None, defaults to the package name
    public Maybe<string> IconNameOverride { get; set; } = Maybe<string>.None;

    // Icon supplied explicitly by the user; it replaces the icons discovered in the application directory
    internal Maybe<IIcon> Icon { get; init; } = Maybe<IIcon>.None;
}
