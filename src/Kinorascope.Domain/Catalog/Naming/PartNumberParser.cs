using System.Globalization;
using System.Text.RegularExpressions;

namespace Kinorascope.Domain.Catalog.Naming;

/// <summary>
/// Detects multi-part suffixes such as <c>CD1</c>, <c>CD 2</c>, <c>Part 1</c>, <c>Disc2</c>, <c>DVD2</c> at the end of a file name
/// (<c>CD</c> is by far the most common in real libraries, then <c>part</c>).
/// </summary>
public static partial class PartNumberParser
{
    /// <summary>Splits a file base name into the shared base and the part number.</summary>
    /// <param name="baseName">File name without extension.</param>
    /// <returns>The base name without the suffix and the part number, or the unchanged name and <see langword="null"/>.</returns>
    public static (string BaseName, int? PartNumber) Split(string baseName)
    {
        ArgumentNullException.ThrowIfNull(baseName);
        var match = PartSuffixPattern().Match(baseName.Trim());
        if (!match.Success)
        {
            return (baseName.Trim(), null);
        }

        var stem = match.Groups["base"].Value.TrimEnd(' ', '-', '_', '.');
        if (stem.Length == 0)
        {
            return (baseName.Trim(), null);
        }

        return (stem, int.Parse(match.Groups["part"].Value, CultureInfo.InvariantCulture));
    }

    [GeneratedRegex(@"^(?<base>.*?)[\s._-]*(?:cd|disc|disk|dvd|part|pt)[\s._-]*(?<part>\d{1,2})$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PartSuffixPattern();
}
