using System.Text;
using CSharpFunctionalExtensions;
using DotnetPackaging.AppImage.Core;
using Zafiro.DivineBytes;

namespace DotnetPackaging.AppImage.Tests;

/// <summary>
/// Gives runtimes with the bytes it was made with, whatever the architecture asked for. Made from a function, it calls
/// it for every runtime it gives, so each AppImage can get different runtime bytes.
/// </summary>
internal sealed class FakeRuntimeProvider(Func<byte[]> runtimeBytes) : IRuntimeProvider
{
    public FakeRuntimeProvider(byte[] runtime) : this(() => runtime)
    {
    }

    public FakeRuntimeProvider(string runtime) : this(Encoding.UTF8.GetBytes(runtime))
    {
    }

    public Task<Result<IRuntime>> Create(Architecture architecture)
    {
        return Task.FromResult(Result.Success<IRuntime>(new Runtime(ByteSource.FromBytes(runtimeBytes()), architecture)));
    }
}
