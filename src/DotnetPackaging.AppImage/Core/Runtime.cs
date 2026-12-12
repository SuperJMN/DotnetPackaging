using CSharpFunctionalExtensions;
using Zafiro.DivineBytes;

namespace DotnetPackaging.AppImage.Core;

internal class Runtime(IByteSource source, Architecture architecture) : IRuntime
{
    public IByteSource Source { get; } = source;
    public Architecture Architecture { get; } = architecture;

    public IAsyncEnumerable<ReadOnlyMemory<byte>> Chunks => Source.Chunks;
    public Maybe<long> Length => Source.Length;
}
