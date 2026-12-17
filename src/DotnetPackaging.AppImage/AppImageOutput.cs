using DotnetPackaging;
using Zafiro.DivineBytes;

namespace DotnetPackaging.AppImage;

/// <summary>
/// Writes an AppImage to a file and, when it carries update information, the .zsync file that describes it, as
/// &lt;output&gt;.zsync. Every way of writing an AppImage file, in the library and in the CLI, goes through here.
/// </summary>
internal static class AppImageOutput
{
    public static Task<Result> Write(IByteSource appImage, string outputPath, Maybe<UpdateInformation> updateInformation)
    {
        return appImage.WriteTo(outputPath)
            .Bind(() => updateInformation.HasValue ? WriteZsync(outputPath) : Task.FromResult(Result.Success()));
    }

    // The .zsync describes the file on disk: reading the AppImage source again would pack it again, with new bytes
    private static Task<Result> WriteZsync(string outputPath)
    {
        return ZsyncFile.Create(FileByteSource.OpenRead(outputPath), System.IO.Path.GetFileName(outputPath))
            .Bind(zsync => zsync.WriteTo(outputPath + ".zsync"));
    }
}
