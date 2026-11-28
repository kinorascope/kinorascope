using System.Globalization;

namespace Kinorascope.Domain.Catalog;

/// <summary>
/// Series/season/episode information parsed from <c>Show (Year)\Season NN\SxEyy - Title.ext</c>.
/// </summary>
/// <param name="ShowTitle">Series title, e.g. <c>Copper Valley</c>.</param>
/// <param name="ShowYear">First year of the series, when present.</param>
/// <param name="SeasonNumber">Season number, when recognised (0 = specials).</param>
/// <param name="EpisodeNumber">Episode number, when recognised.</param>
/// <param name="EpisodeNumberEnd">Last episode number of a multi-episode file (<c>S1E01-E02</c>).</param>
/// <param name="EpisodeTitle">Episode title, when present.</param>
/// <param name="IsRecognised"><see langword="true"/> when season and episode numbers were found.</param>
public sealed record EpisodeInfo(
    string ShowTitle,
    int? ShowYear,
    int? SeasonNumber,
    int? EpisodeNumber,
    int? EpisodeNumberEnd,
    string? EpisodeTitle,
    bool IsRecognised)
{
    /// <summary>Gets the episode code, e.g. <c>S01E02</c> or <c>S01E01-E02</c>.</summary>
    public string Code
    {
        get
        {
            if (SeasonNumber is null || EpisodeNumber is null)
            {
                return SeasonNumber is { } season
                    ? string.Create(CultureInfo.InvariantCulture, $"S{season:00}")
                    : string.Empty;
            }

            var code = string.Create(CultureInfo.InvariantCulture, $"S{SeasonNumber:00}E{EpisodeNumber:00}");
            return EpisodeNumberEnd is { } end && end != EpisodeNumber
                ? string.Create(CultureInfo.InvariantCulture, $"{code}-E{end:00}")
                : code;
        }
    }
}
