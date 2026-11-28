using System.Globalization;
using Kinorascope.Domain.Analysis;
using Kinorascope.Domain.Collection;
using Kinorascope.Domain.Common;

namespace Kinorascope.Domain.Catalog;

/// <summary>What a duplicate group is.</summary>
public enum DuplicateMatch
{
    /// <summary>The same film (title and year, one edition) more than once.</summary>
    SameFilm = 0,

    /// <summary>The same episode more than once (show, season, overlapping episode numbers).</summary>
    SameEpisode = 1,

    /// <summary>The same title and year in different editions (no recommendation).</summary>
    DifferentEditions = 2,

    /// <summary>The same title one year apart (no recommendation; some are different films).</summary>
    Possible = 3,
}

/// <summary>What the search suggests for a copy.</summary>
public enum DuplicateRole
{
    /// <summary>No recommendation (different editions, possible duplicates).</summary>
    None = 0,

    /// <summary>The best copy of the group.</summary>
    Keep = 1,

    /// <summary>A copy that could go — the user removes it himself (Rule #1).</summary>
    CouldGo = 2,
}

/// <summary>A present catalogue item as the duplicate search sees it.</summary>
/// <param name="Id">The item.</param>
/// <param name="LibraryName">Its library.</param>
/// <param name="Kind">Film or episode.</param>
/// <param name="Title">Film title, or the show's title for an episode.</param>
/// <param name="Year">Film year, or the show's year.</param>
/// <param name="Edition">The edition (<c>{edition-…}</c> or what the folder name adds), or <see langword="null"/>.</param>
/// <param name="Season">Season of an episode.</param>
/// <param name="Episode">First episode number of an episode file.</param>
/// <param name="EpisodeEnd">Last episode number of a double episode, or <see langword="null"/>.</param>
/// <param name="AbsoluteFolder">The item's folder.</param>
/// <param name="Files">The item's files (absolute paths, in part order).</param>
/// <param name="SizeBytes">Size of all its files.</param>
/// <param name="Width">Picture width.</param>
/// <param name="Height">Picture height.</param>
/// <param name="FormatLabel">Format badge, e.g. <c>1080p H.264</c>.</param>
/// <param name="VideoCodec">FFmpeg video codec name.</param>
/// <param name="FinalScore">Final quality score, when analysed.</param>
/// <param name="Tier">Quality tier, when analysed.</param>
/// <param name="Verdict">The user's decision, if any.</param>
public sealed record DuplicateCandidate(
    MediaItemId Id,
    string LibraryName,
    MediaItemKind Kind,
    string Title,
    int? Year,
    string? Edition,
    int? Season,
    int? Episode,
    int? EpisodeEnd,
    string AbsoluteFolder,
    IReadOnlyList<string> Files,
    long SizeBytes,
    int? Width,
    int? Height,
    string? FormatLabel,
    string? VideoCodec,
    QualityScore? FinalScore,
    QualityTier? Tier,
    UserVerdictKind? Verdict);

/// <summary>One copy of a duplicate group and what is suggested for it.</summary>
/// <param name="Item">The copy.</param>
/// <param name="Role">Keep, could go, or no suggestion.</param>
public sealed record DuplicateCopy(DuplicateCandidate Item, DuplicateRole Role);

/// <summary>Copies of one film or episode.</summary>
/// <param name="Key">Stable key of the group (title, year / show, season, episode) — stored with <i>Keep all copies</i>.</param>
/// <param name="Match">What the group is.</param>
/// <param name="Copies">The copies, the one to keep first.</param>
public sealed record DuplicateGroup(string Key, DuplicateMatch Match, IReadOnlyList<DuplicateCopy> Copies)
{
    /// <summary>Gets the space freed when every copy that could go is removed.</summary>
    public long FreeableBytes => Copies.Where(copy => copy.Role == DuplicateRole.CouldGo).Sum(copy => copy.Item.SizeBytes);

    /// <summary>Gets the ids of the copies, sorted — a kept group is hidden only while exactly these copies exist.</summary>
    public string ItemsKey => string.Join(',', Copies.Select(copy => copy.Item.Id.Value.ToString("N")).Order(StringComparer.Ordinal));

    /// <summary>Gets the first copy (the one to keep, when there is a recommendation).</summary>
    public DuplicateCandidate First => Copies[0].Item;
}

/// <summary>
/// Finds the duplicates among the present catalogue items. Films with the same title
/// (case, diacritics, punctuation and a leading or trailing <i>The</i> ignored) and year; episodes of the same show with the same
/// season and overlapping episode numbers; films with the same title one year apart as possible duplicates. For the same film or
/// the same episodes (exactly the same numbers) the best copy is suggested to keep: the highest final score — a copy the user marked <i>Confirmed bad</i> or <i>To
/// replace</i> last — then the larger picture, the newer codec and the larger file. Pure; the app never deletes a copy (Rule #1).
/// </summary>
public static class DuplicatePolicy
{
    /// <summary>Returns the duplicate groups: same films and episodes first (most space first), then editions and possible ones.</summary>
    /// <param name="candidates">The present items.</param>
    /// <returns>The groups.</returns>
    public static IReadOnlyList<DuplicateGroup> Find(IEnumerable<DuplicateCandidate> candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        var items = candidates.ToList();
        var groups = new List<DuplicateGroup>();
        var films = items.Where(item => item.Kind == MediaItemKind.Movie).ToList();

        foreach (var same in films.GroupBy(film => (Title: TitleKey(film.Title), film.Year)).Where(group => group.Count() > 1))
        {
            var key = string.Create(CultureInfo.InvariantCulture, $"film|{same.Key.Title}|{same.Key.Year}");
            var oneEdition = same.Select(film => EditionKey(film.Edition)).Distinct(StringComparer.Ordinal).Count() == 1;
            groups.Add(oneEdition ? Recommend(key, DuplicateMatch.SameFilm, same) : Unranked(key, DuplicateMatch.DifferentEditions, same));
        }

        foreach (var title in films.Where(film => film.Year is not null).GroupBy(film => TitleKey(film.Title)))
        {
            var years = title.Select(film => film.Year!.Value).Distinct().Order().ToList();
            for (var i = 1; i < years.Count; i++)
            {
                if (years[i] - years[i - 1] == 1)
                {
                    var key = string.Create(CultureInfo.InvariantCulture, $"possible|{title.Key}|{years[i - 1]}|{years[i]}");
                    groups.Add(Unranked(key, DuplicateMatch.Possible, title.Where(film => film.Year == years[i - 1] || film.Year == years[i])));
                }
            }
        }

        var episodes = items.Where(item => item is { Kind: MediaItemKind.Episode, Season: not null, Episode: not null });
        var seasons = episodes
            .GroupBy(episode => (Show: TitleKey(episode.Title), Season: episode.Season!.Value))
            .SelectMany(season => ByShowYear(season).Select(part => (season.Key.Show, season.Key.Season, part.Episodes, part.Year)));
        foreach (var (show, number, season, year) in seasons)
        {
            foreach (var cluster in Overlapping(season.OrderBy(episode => episode.Episode).ToList()).Where(cluster => cluster.Count > 1))
            {
                var key = string.Create(CultureInfo.InvariantCulture, $"episode|{show}|{number}|{cluster.Min(episode => episode.Episode)}{year}");

                // Only copies of exactly the same episodes are ranked: a double episode E05-E06 next to E06 holds E05 alone.
                var sameNumbers = cluster.Select(episode => (episode.Episode, End: episode.EpisodeEnd ?? episode.Episode)).Distinct().Count() == 1;
                groups.Add(sameNumbers ? Recommend(key, DuplicateMatch.SameEpisode, cluster) : Unranked(key, DuplicateMatch.SameEpisode, cluster));
            }
        }

        return [.. groups
            .OrderBy(group => group.Match is DuplicateMatch.SameFilm or DuplicateMatch.SameEpisode ? 0 : group.Match == DuplicateMatch.DifferentEditions ? 1 : 2)
            .ThenByDescending(group => group.FreeableBytes)
            .ThenBy(group => group.Key, StringComparer.Ordinal)];
    }

    /// <summary>
    /// Splits one season of a show title by the show's year when two years are known — two shows of the same title (a remake) are
    /// not duplicates of each other. One known year (or none) keeps the season together, so the key stays as it was stored.
    /// </summary>
    private static IEnumerable<(List<DuplicateCandidate> Episodes, string Year)> ByShowYear(IEnumerable<DuplicateCandidate> season)
    {
        var episodes = season.ToList();
        if (episodes.Where(episode => episode.Year is not null).Select(episode => episode.Year).Distinct().Count() < 2)
        {
            yield return (episodes, string.Empty);
            yield break;
        }

        foreach (var show in episodes.GroupBy(episode => episode.Year))
        {
            yield return ([.. show], string.Create(CultureInfo.InvariantCulture, $"|{show.Key}"));
        }
    }

    /// <summary>
    /// Returns the key that makes two titles the same: the series' normalisation (case, diacritics, punctuation, a leading
    /// <i>The</i>) and a trailing <i>, The</i> dropped (<c>Glass Orchard, The</c>).
    /// </summary>
    /// <param name="title">The title.</param>
    /// <returns>The key.</returns>
    public static string TitleKey(string? title)
    {
        var key = ShowMatchPolicy.Normalize(title);
        return key.EndsWith(" the", StringComparison.Ordinal) && title!.TrimEnd().EndsWith(", the", StringComparison.OrdinalIgnoreCase) ? key[..^4] : key;
    }

    /// <summary>Returns how new a video codec is (a tie-breaker of the recommendation).</summary>
    /// <param name="codec">FFmpeg codec name.</param>
    /// <returns>Higher is newer.</returns>
    public static int CodecGeneration(string? codec) => codec?.ToUpperInvariant() switch
    {
        "AV1" => 4,
        "HEVC" or "H265" or "VP9" => 3,
        "H264" or "AVC" => 2,
        "MPEG4" or "MSMPEG4V3" or "MSMPEG4V2" or "XVID" or "DIVX" or "VC1" or "WMV3" => 1,
        _ => 0,
    };

    private static DuplicateGroup Recommend(string key, DuplicateMatch match, IEnumerable<DuplicateCandidate> copies)
    {
        var ranked = copies
            .OrderBy(copy => copy.Verdict is UserVerdictKind.ConfirmedBad or UserVerdictKind.ToReplace ? 1 : 0)
            .ThenByDescending(copy => copy.FinalScore?.Tenths ?? -1)
            .ThenByDescending(copy => (long)(copy.Width ?? 0) * (copy.Height ?? 0))
            .ThenByDescending(copy => CodecGeneration(copy.VideoCodec))
            .ThenByDescending(copy => copy.SizeBytes)
            .ThenBy(copy => copy.LibraryName, StringComparer.Ordinal)
            .ThenBy(copy => copy.AbsoluteFolder, StringComparer.Ordinal)
            .ToList();
        return new DuplicateGroup(key, match, [.. ranked.Select((copy, index) => new DuplicateCopy(copy, index == 0 ? DuplicateRole.Keep : DuplicateRole.CouldGo))]);
    }

    private static DuplicateGroup Unranked(string key, DuplicateMatch match, IEnumerable<DuplicateCandidate> copies) =>
        new(key, match, [.. copies
            .OrderBy(copy => copy.Year)
            .ThenBy(copy => copy.LibraryName, StringComparer.Ordinal)
            .ThenBy(copy => copy.AbsoluteFolder, StringComparer.Ordinal)
            .Select(copy => new DuplicateCopy(copy, DuplicateRole.None))]);

    private static string EditionKey(string? edition) => ShowMatchPolicy.Normalize(edition);

    /// <summary>Clusters episode files whose numbers overlap (a double episode E01-E02 meets E02), sorted by first number.</summary>
    private static List<List<DuplicateCandidate>> Overlapping(List<DuplicateCandidate> sorted)
    {
        var clusters = new List<List<DuplicateCandidate>>();
        var last = int.MinValue;
        foreach (var episode in sorted)
        {
            var first = episode.Episode!.Value;
            var end = Math.Max(first, episode.EpisodeEnd ?? first);
            if (clusters.Count > 0 && first <= last)
            {
                clusters[^1].Add(episode);
                last = Math.Max(last, end);
            }
            else
            {
                clusters.Add([episode]);
                last = end;
            }
        }

        return clusters;
    }
}
