using System.Security.Cryptography;
using System.Text;
using CSharpFunctionalExtensions;
using Zafiro.DivineBytes;

namespace DotnetPackaging.Arch;

internal sealed class ArchMtree(DateTimeOffset modificationTime)
{
    private readonly StringBuilder text = new("#mtree\n/set uid=0 gid=0\n");

    public void AddDirectory(ArchEntry entry) => text.Append(Attributes(entry, "dir")).Append('\n');

    public async Task<Result> AddFile(ArchEntry entry, Func<IByteSource, Task<Result<long>>> write)
    {
        if (entry.Content is null)
            return Result.Failure($"Regular archive entry '{entry.Path}' has no content.");

        using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        var digest = Sink.Fold(() => md5, (hash, bytes) =>
        {
            hash.AppendData(bytes);
            return hash;
        });
        var content = entry.Content.Tee(digest.Zip(Sink.Sha256), out var hashes);
        var size = await write(content).ConfigureAwait(false);
        if (size.IsFailure)
            return Result.Failure(size.Error);

        return await hashes.Tap(pair =>
        {
            text.Append(Attributes(entry, "file"))
                .Append($" size={size.Value} md5digest={Convert.ToHexStringLower(pair.Item1.GetHashAndReset())}")
                .Append($" sha256digest={Convert.ToHexStringLower(pair.Item2)}\n");
        }).ConfigureAwait(false);
    }

    public Task<Result<byte[]>> Compress() =>
        ByteSource.FromString(text.ToString(), Encoding.UTF8).Through(Pipe.GZip()).ReadAll();

    private string Attributes(ArchEntry entry, string type) =>
        $"./{Escape(entry.Path)} type={type} mode={Convert.ToString(entry.Mode, 8)} time={modificationTime.ToUnixTimeSeconds()}";

    private static string Escape(string path)
    {
        // libarchive mtree escapes bytes, including each byte of a multibyte UTF-8 character.
        var escaped = new StringBuilder(path.Length);
        foreach (var value in Encoding.UTF8.GetBytes(path))
        {
            if ((char)value is < '!' or > '~' or '#' or '*' or '=' or '?' or '[' or '\\')
                escaped.Append('\\').Append(Convert.ToString(value, 8).PadLeft(3, '0'));
            else
                escaped.Append((char)value);
        }
        return escaped.ToString();
    }
}
