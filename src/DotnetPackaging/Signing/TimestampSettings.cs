using CSharpFunctionalExtensions;

namespace DotnetPackaging.Signing;

/// <summary>
/// The RFC 3161 server that timestamps a signature, if any, and whether a failure to reach it is an error.
/// It is an error when the caller chose the server, and a warning for the default one.
/// </summary>
internal sealed record TimestampSettings(Maybe<string> Url, bool FailOnError)
{
    public static readonly TimestampSettings Disabled = new(Maybe<string>.None, false);

    public static TimestampSettings Create(bool enabled, Maybe<string> url)
    {
        if (!enabled)
        {
            return Disabled;
        }

        if (url.HasNoValue)
        {
            return new TimestampSettings(Rfc3161Timestamper.DefaultTimestampUrl, false);
        }

        var configured = url.Value.Trim();
        var disabled = string.IsNullOrEmpty(configured)
                       || string.Equals(configured, "none", StringComparison.OrdinalIgnoreCase)
                       || string.Equals(configured, "false", StringComparison.OrdinalIgnoreCase);

        return disabled ? Disabled : new TimestampSettings(configured, true);
    }
}
