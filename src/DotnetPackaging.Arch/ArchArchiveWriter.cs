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
            var mtree = new ArchMtree(metadata.ModificationTime);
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
                        mtree.AddDirectory(item);
                        continue;
                    }

                    var added = await mtree.AddFile(item, content => WriteFile(tar, item, content, metadata.ModificationTime)).ConfigureAwait(false);
                    if (added.IsFailure)
                    {
                        output.Dispose();
                        return Result.Failure<MaterializedByteSourceFile>(added.Error);
                    }
                }
            }
            var manifest = await mtree.Compress().ConfigureAwait(false);
            if (manifest.IsFailure)
            {
                output.Dispose();
                return Result.Failure<MaterializedByteSourceFile>(manifest.Error);
            }
            await using var file = File.Open(output.Path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            await using (var compression = new CompressionStream(file, 3, leaveOpen: true))
            await using (var tarStream = File.OpenRead(tarFile.Path))
            {
                await WriteManifest(compression, manifest.Value, metadata.ModificationTime).ConfigureAwait(false);
                await tarStream.CopyToAsync(compression).ConfigureAwait(false);
            }
            return output;
        }
        catch (Exception ex)
        {
            output.Dispose();
            return Result.Failure<MaterializedByteSourceFile>($"Could not write Arch package: {ex.Message}");
        }
    }

    private static async Task<Result<long>> WriteFile(TarWriter tar, ArchEntry item, IByteSource content, DateTimeOffset modificationTime)
    {
        var lease = await content.OpenReadWithLength(".arch-entry").ConfigureAwait(false);
        if (lease.IsFailure)
            return Result.Failure<long>(lease.Error);

        using var read = lease.Value;
        await tar.WriteEntryAsync(new GnuTarEntry(TarEntryType.RegularFile, item.Path)
        {
            DataStream = read.Stream,
            Mode = (UnixFileMode)item.Mode,
            ModificationTime = modificationTime,
        }).ConfigureAwait(false);
        return read.Length;
    }

    private static async Task WriteManifest(Stream destination, byte[] manifest, DateTimeOffset modificationTime)
    {
        using var prefix = new MemoryStream();
        await using var tar = new TarWriter(prefix, TarEntryFormat.Gnu);
        await tar.WriteEntryAsync(new GnuTarEntry(TarEntryType.RegularFile, ".MTREE")
        {
            DataStream = new MemoryStream(manifest),
            Mode = (UnixFileMode)0b110_100_100,
            ModificationTime = modificationTime,
        }).ConfigureAwait(false);
        // Copy before TarWriter.Dispose writes end-of-archive blocks. The staged tar supplies them.
        await destination.WriteAsync(prefix.GetBuffer().AsMemory(0, (int)prefix.Length)).ConfigureAwait(false);
    }
}
