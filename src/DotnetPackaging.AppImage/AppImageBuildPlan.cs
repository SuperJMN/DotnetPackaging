using Zafiro.DivineBytes;

namespace DotnetPackaging.AppImage;

internal record AppImageBuildPlan(
    string ExecutableName,
    string ExecutableTargetPath,
    string IconName,
    PackageMetadata Metadata,
    RootContainer AppDir)
{
    public RootContainer ToRootContainer() => AppDir;
}
