using System.Globalization;
using System.Text.RegularExpressions;

namespace Kinorascope.Domain.Catalog.Naming;

/// <summary>
/// Parses Plex-style movie names: <c>Title (Year)</c>, an optional free-text edition after the year,
/// the Plex <c>{edition-…}</c> tag and ordering prefixes such as <c>01_</c>. Pure and deterministic.
/// </summary>
public static partial class MediaNameParser
{
    private const int MinimumYear = 1880;
    private const int MaximumYear = 2100;

    /// <summary>
    /// Parses a movie. The folder name is the primary source (Plex convention); the file name is the fallback.
    /// </summary>
    /// <param name="folderName">Name of the movie folder, or <see langword="null"/> for files in the library root / flat collections.</param>
    /// <param name="fileBaseName">Main file name without extension and without the part suffix.</param>
    /// <param name="collectionName">Name of the enclosing collection folder, if any.</param>
    /// <returns>The title information.</returns>
    public static TitleInfo ParseMovie(string? folderName, string fileBaseName, string? collectionName)
    {
        ArgumentNullException.ThrowIfNull(fileBaseName);
        var fromFolder = string.IsNullOrWhiteSpace(folderName) ? null : ParseName(folderName);
        var fromFile = ParseName(fileBaseName);
        var chosen = fromFolder is { IsRecognised: true } ? fromFolder : fromFile.IsRecognised ? fromFile : fromFolder ?? fromFile;

        return new TitleInfo(
            chosen.Title,
            chosen.Year,
            chosen.Edition,
            string.IsNullOrWhiteSpace(collectionName) ? null : StripOrderingPrefix(collectionName.Trim()),
            folderName,
            fileBaseName,
            chosen.IsRecognised);
    }

    /// <summary>Parses a single name such as <c>12 - Lantern Watch (2008) Extended Cut</c>.</summary>
    /// <param name="name">Folder name or file name without extension.</param>
    /// <returns>The parsed parts.</returns>
    public static ParsedName ParseName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var text = CollapseWhitespace(name);

        string? edition = null;
        var editionMatch = PlexEditionPattern().Match(text);
        if (editionMatch.Success)
        {
            edition = NullIfEmpty(editionMatch.Groups["edition"].Value);
            text = CollapseWhitespace(text.Remove(editionMatch.Index, editionMatch.Length));
        }

        text = StripOrderingPrefix(text);

        var yearMatch = YearPattern().Matches(text).LastOrDefault(m => IsPlausibleYear(m.Groups["year"].Value));
        if (yearMatch is null)
        {
            return new ParsedName(text.Length > 0 ? text : name.Trim(), null, null, edition, false);
        }

        var title = CollapseWhitespace(text[..yearMatch.Index]).TrimEnd(' ', '-', '_', '.');
        var rest = CollapseWhitespace(text[(yearMatch.Index + yearMatch.Length)..]).Trim(' ', '-', '_', '.');
        var year = int.Parse(yearMatch.Groups["year"].Value, CultureInfo.InvariantCulture);
        int? endYear = yearMatch.Groups["end"].Success
            ? int.Parse(yearMatch.Groups["end"].Value, CultureInfo.InvariantCulture)
            : null;

        edition ??= NullIfEmpty(rest);
        return title.Length == 0
            ? new ParsedName(text, null, null, edition, false)
            : new ParsedName(title, year, endYear, edition, true, yearMatch.Groups["dash"].Success);
    }

    /// <summary>Removes an ordering prefix such as <c>01_</c> (used in <c>Skyreach Saga\01_Skyreach - …</c>).</summary>
    /// <param name="name">The name.</param>
    /// <returns>The name without the prefix.</returns>
    public static string StripOrderingPrefix(string name) => OrderingPrefixPattern().Replace(name, string.Empty).Trim();

    private static bool IsPlausibleYear(string value) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var year) &&
        year is >= MinimumYear and <= MaximumYear;

    private static string CollapseWhitespace(string value) => WhitespacePattern().Replace(value, " ").Trim();

    private static string? NullIfEmpty(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    [GeneratedRegex(@"\{edition-(?<edition>[^}]*)\}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PlexEditionPattern();

    // Hyphen, en dash (U+2013) and em dash (U+2014): "Cartelia - Baja (2018–2021)" uses an en dash.
    [GeneratedRegex(@"\((?<year>\d{4})(?:\s*(?<dash>[-\u2013\u2014])\s*(?<end>\d{4})?)?\)", RegexOptions.CultureInvariant)]
    private static partial Regex YearPattern();

    [GeneratedRegex(@"^\d{1,3}_\s*", RegexOptions.CultureInvariant)]
    private static partial Regex OrderingPrefixPattern();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex WhitespacePattern();
}

/// <summary>Result of parsing one name.</summary>
/// <param name="Title">The title text before the year (or the whole name when no year was found).</param>
/// <param name="Year">The (first) year, when found.</param>
/// <param name="EndYear">The end year of a range such as <c>(2018-2020)</c>.</param>
/// <param name="Edition">Edition text, when present.</param>
/// <param name="IsRecognised"><see langword="true"/> when a plausible year was found.</param>
/// <param name="IsOpenRange"><see langword="true"/> for <c>(2024-)</c> style years (running series).</param>
public sealed record ParsedName(
    string Title, int? Year, int? EndYear, string? Edition, bool IsRecognised, bool IsOpenRange = false);
