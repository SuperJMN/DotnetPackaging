using System.Text;
using Zafiro.DivineBytes;

namespace DotnetPackaging.AppImage.Core;

/// <summary>
/// Writes update information into the <c>.upd_info</c> section of an AppImage runtime, where
/// <c>--appimage-updateinformation</c> and update tools read it.
/// </summary>
internal static class RuntimeUpdateInformation
{
    private const string SectionName = ".upd_info";

    /// <summary>
    /// The runtime carrying the update information, when there is any. The runtime is read once, into memory.
    /// Without update information it is returned as it is.
    /// </summary>
    public static Task<Result<IRuntime>> With(this IRuntime runtime, Maybe<UpdateInformation> updateInformation)
    {
        return updateInformation
            .Map(information => runtime.ReadAll()
                .Bind(bytes => Embed(bytes, information))
                .Map(IRuntime (patched) => new Runtime(ByteSource.FromBytes(patched), runtime.Architecture)))
            .GetValueOrDefault(() => Task.FromResult(Result.Success(runtime)));
    }

    /// <summary>A copy of the runtime whose <c>.upd_info</c> section holds the update information, ended by NUL.</summary>
    private static Result<byte[]> Embed(byte[] runtime, UpdateInformation updateInformation)
    {
        var value = Encoding.UTF8.GetBytes(updateInformation.ToString());

        return ElfSections.Find(runtime, SectionName)
            .MapError(error => $"The AppImage runtime cannot carry update information: {error}")
            .Ensure(section => value.Length + 1 <= section.Size,
                section => $"The update information takes {value.Length + 1} bytes with its terminating NUL, but the {SectionName} section of the AppImage runtime holds {section.Size}")
            .Map(section =>
            {
                var patched = (byte[])runtime.Clone();
                var area = patched.AsSpan(section.Offset, section.Size);
                area.Clear();
                value.CopyTo(area);
                return patched;
            });
    }
}
