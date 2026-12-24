using System.Security.Cryptography;

namespace DotnetPackaging.Msix.Core.Signing;

/// <summary>
/// The SHA-256 digests of the parts of a package that its signature covers.
/// </summary>
/// <param name="Payload">Every ZIP local entry, as written, up to the signature.</param>
/// <param name="CentralDirectory">The central directory and end records the package would have without the signature.</param>
/// <param name="ContentTypes">The uncompressed [Content_Types].xml.</param>
/// <param name="BlockMap">The uncompressed AppxBlockMap.xml.</param>
internal sealed record MsixDigests(byte[] Payload, byte[] CentralDirectory, byte[] ContentTypes, byte[] BlockMap)
{
    /// <summary>
    /// The digest the signature carries: a magic number and then each digest after its four letter name.
    /// </summary>
    public byte[] ToBytes()
    {
        return
        [
            .."APPX"u8,
            .."AXPC"u8, ..Payload,
            .."AXCD"u8, ..CentralDirectory,
            .."AXCT"u8, ..ContentTypes,
            .."AXBM"u8, ..BlockMap
        ];
    }
}
