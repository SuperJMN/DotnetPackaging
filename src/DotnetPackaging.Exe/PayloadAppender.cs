using System.Text;
using CSharpFunctionalExtensions;
using DotnetPackaging;
using Zafiro.DivineBytes;

namespace DotnetPackaging.Exe;

internal static class PayloadAppender
{
    private const string Magic = "DPACKEXE1";

    public static Task<Result<IByteSource>> Append(IByteSource stub, IByteSource payload)
    {
        var payloadLength = payload.KnownLength();
        if (payloadLength.HasValue)
        {
            return Task.FromResult(Result.Success<IByteSource>(
                stub.Append(payload).Append(Footer(payloadLength.Value))));
        }

        return Task.FromResult(Result.Success(ByteSource.Using(
            _ => payload.ToTempFile(".exe-payload"),
            payloadFile => stub.Append(payloadFile.ToByteSource()).Append(Footer(payloadFile.Length)))));
    }

    private static IByteSource Footer(long payloadLength)
    {
        var lengthBytes = BitConverter.GetBytes(payloadLength);
        var magicBytes = Encoding.ASCII.GetBytes(Magic);
        var footerBytes = lengthBytes.Concat(magicBytes).ToArray();
        return ByteSource.FromBytes(footerBytes);
    }
}
