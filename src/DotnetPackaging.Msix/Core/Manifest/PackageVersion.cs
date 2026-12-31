using System.Globalization;
using CSharpFunctionalExtensions;

namespace DotnetPackaging.Msix.Core.Manifest;

/// <summary>
/// The four numbers, from 0 to 65535, that Windows requires as the version of a package.
/// </summary>
internal sealed record PackageVersion(ushort Major, ushort Minor, ushort Build, ushort Revision)
{
    private const int Parts = 4;

    /// <summary>
    /// Reads a version of up to four numbers, where the missing ones are 0.
    /// </summary>
    public static Result<PackageVersion> Parse(string text)
    {
        var numbers = text.Split('.')
            .Select(part => ushort.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : Maybe<ushort>.None)
            .ToList();

        return numbers.Count <= Parts && numbers.All(number => number.HasValue)
            ? Result.Success(FromNumbers(numbers.Select(number => number.Value).Concat(Enumerable.Repeat((ushort)0, Parts)).ToList()))
            : Result.Failure<PackageVersion>($"'{text}' is not a valid MSIX version. It must have up to four numbers from 0 to 65535, such as 1.2.3.0.");
    }

    public override string ToString() => $"{Major}.{Minor}.{Build}.{Revision}";

    private static PackageVersion FromNumbers(IReadOnlyList<ushort> numbers) => new(numbers[0], numbers[1], numbers[2], numbers[3]);
}
