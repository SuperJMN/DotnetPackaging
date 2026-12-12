using Zafiro.DivineBytes;

namespace DotnetPackaging.AppImage.Core;

internal static class RuntimeFactory
{
    // Static type 2 runtime: it bundles squashfuse and libfuse, so the AppImage does not
    // depend on the host's glibc or on libfuse2 being installed.
    private static readonly Dictionary<Architecture, Uri> RuntimeUrls = new()
    {
        { Architecture.X86, new("https://github.com/AppImage/type2-runtime/releases/download/continuous/runtime-i686") },
        { Architecture.X64, new("https://github.com/AppImage/type2-runtime/releases/download/continuous/runtime-x86_64") },
        { Architecture.Arm32, new("https://github.com/AppImage/type2-runtime/releases/download/continuous/runtime-armhf") },
        { Architecture.Arm64, new("https://github.com/AppImage/type2-runtime/releases/download/continuous/runtime-aarch64") },
    };

    private static readonly HttpClient HttpClient = new();

    public static Task<Result<IRuntime>> Create(Architecture architecture)
    {
        return Task.FromResult(RuntimeUrls
            .TryFind(architecture).ToResult($"Could not find architecture {architecture}")
            .Map(uri => ByteSource.FromUri(uri, HttpClient))
            .Map(IRuntime (source) => new Runtime(source, architecture)));
    }
}
