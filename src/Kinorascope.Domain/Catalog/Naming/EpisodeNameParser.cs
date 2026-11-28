using System.Globalization;
using System.Text.RegularExpressions;

namespace Kinorascope.Domain.Catalog.Naming;

/// <summary>
/// Parses series layouts: <c>Show (Year[-[Year]])\Season NN\SxEyy - Episode Title.ext</c>.
/// Also understands <c>S01E01-E02</c> multi-episode files and <c>1x02</c> numbering.
/// </summary>
public static partial class EpisodeNameParser
{
    /// <summary>Parses one episode file.</summary>
    /// <param name="showFolderName">Name of the show folder (first folder below the library root).</param>
    /// <param name="seasonFolderName">Name of the folder that contains the file, when it is not the show folder.</param>
    /// <param name="fileBaseName">File name without extension.</param>
    /// <returns>The episode information.</returns>
    public static EpisodeInfo Parse(string showFolderName, string? seasonFolderName, string fileBaseName)
    {
        ArgumentNullException.ThrowIfNull(showFolderName);
        ArgumentNullException.ThrowIfNull(fileBaseName);

        var show = MediaNameParser.ParseName(showFolderName);
        var seasonFromFolder = seasonFolderName is null ? null : ParseSeasonFolder(seasonFolderName);

        int? season = seasonFromFolder;
        int? episode = null;
        int? episodeEnd = null;
        string? episodeTitle = null;

        var match = SeasonEpisodePattern().Match(fileBaseName);
        if (!match.Success)
        {
            match = CrossNumberingPattern().Match(fileBaseName);
        }

        if (match.Success)
        {
            season = int.Parse(match.Groups["season"].Value, CultureInfo.InvariantCulture);
            episode = int.Parse(match.Groups["episode"].Value, CultureInfo.InvariantCulture);
            episodeEnd = match.Groups["end"].Success
                ? int.Parse(match.Groups["end"].Value, CultureInfo.InvariantCulture)
                : null;
            // Remove only the separator (" - ", "_", "."); keep dots that belong to the title ("...And The Kettle's On").
            var rest = LeadingSeparatorPattern().Replace(fileBaseName[(match.Index + match.Length)..], string.Empty).TrimEnd();
            episodeTitle = rest.Length > 0 ? rest : null;
        }
        else
        {
            var cleaned = fileBaseName.Trim();
            episodeTitle = cleaned.Length > 0 ? cleaned : null;
        }

        return new EpisodeInfo(
            show.Title,
            show.Year,
            season,
            episode,
            episodeEnd,
            episodeTitle,
            season is not null && episode is not null);
    }

    /// <summary>Parses a season folder name (<c>Season 01</c>, <c>Series 2</c>, <c>Specials</c> = 0).</summary>
    /// <param name="folderName">Folder name.</param>
    /// <returns>The season number, or <see langword="null"/> when the folder is not a season folder.</returns>
    public static int? ParseSeasonFolder(string folderName)
    {
        ArgumentNullException.ThrowIfNull(folderName);
        var trimmed = folderName.Trim();
        if (trimmed.Equals("Specials", StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }

        var match = SeasonFolderPattern().Match(trimmed);
        return match.Success ? int.Parse(match.Groups["season"].Value, CultureInfo.InvariantCulture) : null;
    }

    [GeneratedRegex(@"[Ss](?<season>\d{1,3})\s*[Ee](?<episode>\d{1,3})(?:\s*-?\s*[Ee](?<end>\d{1,3}))?", RegexOptions.CultureInvariant)]
    private static partial Regex SeasonEpisodePattern();

    [GeneratedRegex(@"\b(?<season>\d{1,2})x(?<episode>\d{2,3})\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex CrossNumberingPattern();

    [GeneratedRegex(@"^(?:season|series|staffel|sezona)\s*(?<season>\d{1,3})$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex SeasonFolderPattern();

    [GeneratedRegex(@"^[\s_.]?[\s_]*-?[\s_]*", RegexOptions.CultureInvariant)]
    private static partial Regex LeadingSeparatorPattern();
}
