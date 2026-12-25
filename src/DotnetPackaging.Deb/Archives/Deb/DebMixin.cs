using CSharpFunctionalExtensions;
using DotnetPackaging.Deb.Archives.Ar;
using DotnetPackaging.Deb.Archives.Tar;
using Zafiro.DivineBytes;

namespace DotnetPackaging.Deb.Archives.Deb;

internal static class DebMixin
{
    public static IByteSource ToByteSource(this DebFile debFile)
    {
        ArFile arFile = new ArFile(Signature(debFile), ControlTar(debFile), DataTar(debFile));
        return arFile.ToByteSource();
    }

    private static ArEntry DataTar(DebFile debFile)
    {
        TarFile dataTarFile = new TarFile(debFile.Entries);
        var properties = DefaultProperties(debFile);
        return new ArEntry("data.tar.gz", Compress(dataTarFile), properties);
    }

    private static ArEntry Signature(DebFile debFile)
    {
        var properties = DefaultProperties(debFile);

        var signature = "2.0\n";

        return new ArEntry("debian-binary", Utf8ByteSource(signature), properties);
    }

    private static ArEntry ControlTar(DebFile debFile)
    {
        var properties = DefaultProperties(debFile);
        var controlTarFile = ControlTarFile(debFile);
        return new ArEntry("control.tar.gz", Compress(controlTarFile), properties);
    }

    private static IByteSource Compress(TarFile tarFile)
    {
        return tarFile.ToByteSource().Through(Pipe.GZip());
    }

    private static TarFile ControlTarFile(DebFile deb)
    {
        var fileProperties = new TarFileProperties()
        {
            Mode = UnixPermissions.Parse("644"),
            GroupId = 0,
            GroupName = "root",
            OwnerId = 0,
            OwnerUsername = "root",
            LastModification = deb.Metadata.ModificationTime,
        };

        var executableProperties = new TarFileProperties()
        {
            Mode = UnixPermissions.Parse("755"),
            GroupId = 0,
            GroupName = "root",
            OwnerId = 0,
            OwnerUsername = "root",
            LastModification = deb.Metadata.ModificationTime,
        };

        var dirProperties = new TarDirectoryProperties()
        {
            Mode = UnixPermissions.Parse("755"),
            GroupId = 0,
            GroupName = "root",
            OwnerId = 0,
            OwnerUsername = "root",
            LastModification = deb.Metadata.ModificationTime,
        };

        var items = new[]
        {
            Maybe.From(deb.Metadata.Package).Map(s => $"Package: {s}"),
            Maybe.From($"Version: {LinuxPackageVersion.ForDebAndRpm(deb.Metadata.Version)}"),
            Maybe.From(deb.Metadata.Architecture).Map(s => $"Architecture: {s.Name}"),
            deb.Metadata.Section.Map(s => $"Section: {s}"),
            deb.Metadata.Priority.Map(s => $"Priority: {s}"),
            deb.Metadata.Maintainer.Map(s => $"Maintainer: {s}"),
            Maybe.From($"Installed-Size: {InstalledSize(deb)}"),
            deb.Metadata.Recommends.Map(s => $"Recommends: {s}"),
            deb.Metadata.Homepage.Or(deb.Metadata.Url).Map(uri => $"Homepage: {uri}"),
            deb.Metadata.VcsGit.Map(s => $"Vcs-Git: {s}"),
            deb.Metadata.VcsBrowser.Map(s => $"Vcs-Browser: {s}"),
            // Description is mandatory in Debian control files
            Maybe.From($"Description: {deb.Metadata.Description.GetValueOrDefault(deb.Metadata.Name)}"),
        };

        var content = items.Compose() + "\n";

        var file = Utf8ByteSource(content);

        var entries = new List<TarEntry>
        {
            new DirectoryTarEntry("./", dirProperties),
            new FileTarEntry("./control", file, fileProperties)
        };

        if (deb.Scripts.PostInst.HasValue)
        {
            entries.Add(new FileTarEntry("./postinst", Utf8ByteSource(deb.Scripts.PostInst.Value), executableProperties));
        }

        if (deb.Scripts.PreRm.HasValue)
        {
            entries.Add(new FileTarEntry("./prerm", Utf8ByteSource(deb.Scripts.PreRm.Value), executableProperties));
        }

        if (deb.Scripts.PostRm.HasValue)
        {
            entries.Add(new FileTarEntry("./postrm", Utf8ByteSource(deb.Scripts.PostRm.Value), executableProperties));
        }

        var controlTarFile = new TarFile(entries.ToArray());
        return controlTarFile;
    }

    // In KiB. Like dpkg-gencontrol, each file is rounded up and any other entry counts as 1
    private static long InstalledSize(DebFile deb)
    {
        return deb.Metadata.InstalledSize
            .Map(KibiBytes)
            .GetValueOrDefault(() => deb.Entries.Sum(entry => entry is FileTarEntry file
                ? KibiBytes(file.Content.KnownLength().GetValueOrDefault(0))
                : 1));
    }

    private static long KibiBytes(long bytes) => (bytes + 1023) / 1024;

    private static IByteSource Utf8ByteSource(string value)
    {
        return ByteSource.FromString(value);
    }

    private static UnixFileProperties DefaultProperties(DebFile debFile)
    {
        return new UnixFileProperties
        {
            Mode = UnixPermissions.Parse("644"),
            GroupId = 0,
            OwnerId = 0,
            GroupName = "root",
            OwnerUsername = "root",
            LastModification = debFile.Metadata.ModificationTime
        };
    }
}
