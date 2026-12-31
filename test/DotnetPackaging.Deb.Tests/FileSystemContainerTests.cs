using CSharpFunctionalExtensions;
using DotnetPackaging;
using Zafiro.DivineBytes;

namespace DotnetPackaging.Deb.Tests;

public class FileSystemContainerTests
{
    [Fact]
    public async Task Symbolic_links_to_files_provide_the_contents_of_their_target()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var target = System.IO.Path.Combine(directory.FullName, "libnative.so.1.2.3");
            await File.WriteAllTextAsync(target, "Longer than the path that the link stores");
            try
            {
                File.CreateSymbolicLink(System.IO.Path.Combine(directory.FullName, "libnative.so.1"), "libnative.so.1.2.3");
                File.CreateSymbolicLink(System.IO.Path.Combine(directory.FullName, "libnative.so"), "libnative.so.1");
            }
            catch (IOException) when (OperatingSystem.IsWindows())
            {
                return; // Windows only lets administrators and developers create symbolic links
            }

            foreach (var file in new FileSystemContainer(directory).Resources)
            {
                var content = await file.ReadAll();

                content.IsSuccess.Should().BeTrue(content.IsFailure ? content.Error : string.Empty);
                content.Value.Should().Equal(await File.ReadAllBytesAsync(target));
                file.Length.Value.Should().Be(content.Value.Length);
            }
        }
        finally
        {
            directory.Delete(true);
        }
    }
}
