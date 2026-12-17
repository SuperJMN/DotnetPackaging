namespace DotnetPackaging.AppImage;

/// <summary>
/// The update information of an AppImage: the string its runtime carries in the <c>.upd_info</c> section, which tells
/// update tools such as AppImageUpdate where to find newer versions. <see cref="ToString"/> gives the string.
/// </summary>
public sealed record UpdateInformation
{
    private const char Separator = '|';

    // Each transport appimagetool accepts, with the number of fields that follow it
    private static readonly IReadOnlyDictionary<string, int> Transports = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        ["zsync"] = 1,
        ["gh-releases-zsync"] = 4,
        ["pling-v1-zsync"] = 2,
    };

    private readonly string value;

    private UpdateInformation(string value)
    {
        this.value = value;
    }

    /// <summary>
    /// Reads update information such as <c>zsync|https://example.com/MyApp-x86_64.AppImage.zsync</c>,
    /// <c>gh-releases-zsync|owner|repo|latest|MyApp-*-x86_64.AppImage.zsync</c> or
    /// <c>pling-v1-zsync|product-id|MyApp-*-x86_64.AppImage</c>.
    /// </summary>
    public static Result<UpdateInformation> Parse(string raw)
    {
        if (raw is null)
        {
            return Result.Failure<UpdateInformation>("The update information is missing");
        }

        var parts = raw.Split(Separator);
        var transport = parts[0];

        return Transports.TryFind(transport)
            .ToResult($"Unknown update information transport '{transport}' in '{raw}': expected zsync, gh-releases-zsync or pling-v1-zsync")
            .Ensure(fields => parts.Length - 1 == fields,
                fields => $"'{transport}' update information takes {fields} field(s) after the transport, separated by '|', but '{raw}' has {parts.Length - 1}")
            .Bind(_ => FromFields(parts));
    }

    /// <summary>
    /// Update information for releases on GitHub: <c>gh-releases-zsync|owner|repo|release|zsyncPattern</c>, where
    /// release is <c>latest</c> or a tag and zsyncPattern matches the name of the <c>.zsync</c> asset, with <c>*</c>
    /// for the version.
    /// </summary>
    public static Result<UpdateInformation> GitHubReleases(string owner, string repo, string release, string zsyncPattern)
    {
        return FromFields(["gh-releases-zsync", owner, repo, release, zsyncPattern]);
    }

    /// <summary>
    /// Update information for a <c>.zsync</c> file at a fixed http or https URL: <c>zsync|url</c>.
    /// </summary>
    public static Result<UpdateInformation> Zsync(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);

        return Result.Success(url)
            .Ensure(candidate => candidate.IsAbsoluteUri, $"The .zsync URL '{url}' must be absolute")
            .Ensure(candidate => candidate.Scheme == Uri.UriSchemeHttp || candidate.Scheme == Uri.UriSchemeHttps,
                $"The .zsync URL '{url}' must use http or https")
            .Bind(candidate => FromFields(["zsync", candidate.AbsoluteUri]));
    }

    /// <summary>The update information string, as the runtime carries it.</summary>
    public override string ToString() => value;

    private static Result<UpdateInformation> FromFields(IReadOnlyList<string?> fields)
    {
        return fields
            .Select((field, index) => CheckField(field, index))
            .Combine()
            .Map(checkedFields => new UpdateInformation(string.Join(Separator, checkedFields)));
    }

    private static Result<string> CheckField(string? field, int index)
    {
        return Result.Success(field ?? string.Empty)
            .Ensure(candidate => !string.IsNullOrWhiteSpace(candidate), $"Field {index} of the update information is empty")
            .Ensure(candidate => !candidate.Contains(Separator), $"Field {index} of the update information ('{field}') contains '|', which separates the fields")
            .Ensure(candidate => !candidate.Any(char.IsControl), $"Field {index} of the update information contains control characters");
    }
}
