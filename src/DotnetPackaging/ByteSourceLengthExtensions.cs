using CSharpFunctionalExtensions;
using Zafiro.DivineBytes;

namespace DotnetPackaging;

public static class ByteSourceLengthExtensions
{
    /// <summary>
    /// Returns length metadata already carried by the byte source.
    /// </summary>
    /// <remarks>
    /// This method must stay metadata-only. Never compute length by reading the source, calling ReadAll,
    /// or writing the source to memory/disk; callers that require a stream length must decide explicitly
    /// whether unknown length justifies materialization.
    /// </remarks>
    public static Maybe<long> KnownLength(this IByteSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return source.Length;
    }
}
