using System.Text;
using Zafiro.DivineBytes;

namespace DotnetPackaging;

/// <summary>
/// Generates the desktop entry (.desktop) of an application, for every format that ships one.
/// Optional keys are omitted when their value was not supplied.
/// </summary>
public static class DesktopEntryGenerator
{
    // AppImage catalogs and menus need a main category; Utility is the most neutral one
    private const string DefaultCategory = "Utility";

    /// <param name="metadata">The package metadata.</param>
    /// <param name="executablePath">The installed path of the executable, for Exec.</param>
    /// <param name="iconName">The name of the icon the format installs, for Icon.</param>
    /// <param name="logger">Receives the warning about missing categories.</param>
    /// <param name="formatKeys">Keys that belong only to the calling format, written last.</param>
    public static IByteSource Generate(
        PackageMetadata metadata,
        string executablePath,
        Maybe<string> iconName,
        ILogger logger,
        params (string Key, string Value)[] formatKeys)
    {
        var lines = new[]
            {
                Maybe.From("[Desktop Entry]"),
                Maybe.From("Type=Application"),
                Maybe.From($"Name={Escape(metadata.Name)}"),
                metadata.Comment.Or(metadata.Summary).Or(metadata.Description).Map(comment => $"Comment={Escape(comment)}"),
                iconName.Map(name => $"Icon={Escape(name)}"),
                Maybe.From($"Exec={EscapeExec(executablePath)}"),
                Maybe.From($"Terminal={metadata.IsTerminal.ToString().ToLowerInvariant()}"),
                Maybe.From($"Categories={List(Categories(metadata, logger))}"),
                metadata.Keywords.Map(keywords => $"Keywords={List(keywords)}"),
                metadata.StartupWmClass.Map(wmClass => $"StartupWMClass={Escape(wmClass)}"),
                metadata.Vendor.Map(vendor => $"X-Developer-Name={Escape(vendor)}"),
            }
            .Choose()
            .Concat(formatKeys.Select(pair => $"{pair.Key}={Escape(pair.Value)}"));

        // Desktop entries are UTF-8 with LF line endings
        return ByteSource.FromString(string.Concat(lines.Select(line => line + "\n")), new UTF8Encoding(false));
    }

    private static IEnumerable<string> Categories(PackageMetadata metadata, ILogger logger)
    {
        metadata.Categories.ExecuteNoValue(() => logger.Warning(
            "No categories supplied for '{AppName}': the desktop entry declares Categories={DefaultCategory}. Provide a main category to place the application correctly in application menus",
            metadata.Name,
            DefaultCategory));

        return metadata.Categories
            .Map(categories => categories.AdditionalCategories.Select(category => category.ToString()).Prepend(categories.Main.ToString()))
            .GetValueOrDefault([DefaultCategory]);
    }

    // Lists end with a semicolon; a semicolon inside an item is escaped
    private static string List(IEnumerable<string> items)
    {
        return string.Concat(items.Select(item => Escape(item).Replace(";", "\\;", StringComparison.Ordinal) + ";"));
    }

    // Exec arguments are quoted in double quotes (", `, $, \ backslash-escaped) with literal % as %%,
    // then escaped at the string-value level because parsers unescape string values before unquoting Exec.
    private static string EscapeExec(string executablePath)
    {
        var quoted = executablePath
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal)
            .Replace("$", "\\$", StringComparison.Ordinal)
            .Replace("`", "\\`", StringComparison.Ordinal)
            .Replace("%", "%%", StringComparison.Ordinal);

        return Escape($"\"{quoted}\"");
    }

    // The escape sequences of string values: leading spaces become \s so parsers keep them,
    // and backslashes and control characters are escaped so raw line breaks do not end the entry.
    private static string Escape(string value)
    {
        var builder = new StringBuilder(value.Length);
        var leadingWhitespace = true;

        foreach (var character in value)
        {
            if (leadingWhitespace && character == ' ')
            {
                builder.Append("\\s");
                continue;
            }

            if (character != '\t')
            {
                leadingWhitespace = false;
            }

            switch (character)
            {
                case '\\':
                    builder.Append("\\\\");
                    break;
                case '\n':
                    builder.Append("\\n");
                    break;
                case '\t':
                    builder.Append("\\t");
                    break;
                case '\r':
                    builder.Append("\\r");
                    break;
                default:
                    builder.Append(character);
                    break;
            }
        }

        return builder.ToString();
    }
}
