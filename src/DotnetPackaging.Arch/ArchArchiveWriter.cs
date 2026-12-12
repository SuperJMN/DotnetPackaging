using System.Formats.Tar;
using CSharpFunctionalExtensions;
using SharpCompress.Compressors.ZStandard;
using Zafiro.DivineBytes;

namespace DotnetPackaging.Arch;

internal static class ArchArchiveWriter
{
    public static IByteSource Build(PackageMetadata metadata, ArchLayout layout) =>
        ByteSourceMaterializationExtensions.FromTempFileFactory(
            () => Write(metadata, layout));

    private static async Task<Result<MaterializedByteSourceFile>> Write(
        PackageMetadata metadata,
        ArchLayout layout)
    {
        var output = MaterializedByteSourceFile.Create(".pkg.tar.zst");
        using var tarFile = MaterializedByteSourceFile.Create(".tar");
        try
        {
            await using (var tarStream = File.Open(tarFile.Path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await using var tar = new TarWriter(tarStream, TarEntryFormat.Gnu, leaveOpen: true);
                foreach (var item in layout.Entries)
                {
                    if (item.IsDirectory)
                    {
                        await tar.WriteEntryAsync(new GnuTarEntry(TarEntryType.Directory, item.Path + "/")
                        {
                            Mode = (UnixFileMode)item.Mode,
                            Uid = 0,
                            Gid = 0,
                            ModificationTime = metadata.ModificationTime.UtcDateTime,
                        }).ConfigureAwait(false);
                        continue;
                    }

                    var content = item.Content
                        ?? throw new InvalidOperationException($"Regular archive entry '{item.Path}' has no content.");
                    var lease = await content.OpenReadWithLength(".arch-entry").ConfigureAwait(false);
                    if (lease.IsFailure)
                    {
                        output.Dispose();
                        return Result.Failure<MaterializedByteSourceFile>(lease.Error);
                    }
                    using var read = lease.Value;
                    var entry = new GnuTarEntry(TarEntryType.RegularFile, item.Path)
                    {
                        DataStream = read.Stream,
                        Mode = (UnixFileMode)item.Mode,
                        Uid = 0,
                        Gid = 0,
                        ModificationTime = metadata.ModificationTime.UtcDateTime,
                    };
                    await tar.WriteEntryAsync(entry).ConfigureAwait(false);
                }
            }
            await using var file = File.Open(output.Path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            await using (var compression = new CompressionStream(file, 3, leaveOpen: true))
            await using (var tarStream = File.OpenRead(tarFile.Path))
                await tarStream.CopyToAsync(compression).ConfigureAwait(false);
            return output;
        }
        catch (Exception ex)
        {
            output.Dispose();
            return Result.Failure<MaterializedByteSourceFile>($"Could not write Arch package: {ex.Message}");
        }
    }
}
