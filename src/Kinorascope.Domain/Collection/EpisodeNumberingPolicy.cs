using Kinorascope.Domain.Common;

namespace Kinorascope.Domain.Collection;

/// <summary>The user's files in the episode numbering of the reference database.</summary>
/// <param name="Episodes">The files in reference numbering (in order mode a multi-episode file becomes one entry per episode).</param>
/// <param name="UnplacedFiles">Files that could not be placed (no matching title; more files than episodes in order mode).</param>
public sealed record NumberedEpisodes(IReadOnlyList<OwnedEpisode> Episodes, int UnplacedFiles);

/// <summary>
/// Translates the user's episode files into the episode numbering of the reference database before the gaps are
/// computed, so that files numbered differently from TMDB are not reported as missing:
/// <list type="bullet">
///   <item><see cref="EpisodeNumberingMode.FileNumbers"/> — season and episode numbers of the file names (unchanged);</item>
///   <item><see cref="EpisodeNumberingMode.Titles"/> — the episode title of the file name equals a reference title (diacritics,
///   punctuation and a bracketed original title ignored; a near-equal title (≥ <see cref="TitleSimilarity"/>) counts when it is the
///   only one); titles used more than once by the reference (<c>Episode 1</c>, <c>Pilot</c> in two seasons) are not used;</item>
///   <item><see cref="EpisodeNumberingMode.Order"/> — all files one after another fill the reference episodes in aired order;</item>
///   <item><see cref="EpisodeNumberingMode.SeasonTable"/> — the user's rows "your season L from episode a = TMDB season T from
///   episode b"; files no row applies to keep their numbers.</item>
/// </list>
/// Specials (season 0) are never compared. Pure.
/// </summary>
public static class EpisodeNumberingPolicy
{
    /// <summary>Similarity from which a title that is not exactly equal still identifies an episode.</summary>
    public const double TitleSimilarity = 0.9;

    /// <summary>Most rows a season table may have.</summary>
    public const int MaxTableRows = 200;

    /// <summary>Translates the files.</summary>
    /// <param name="mode">The numbering mode.</param>
    /// <param name="table">The user's season table (season-table mode only).</param>
    /// <param name="owned">The user's episode files.</param>
    /// <param name="reference">The reference episodes (regular seasons).</param>
    /// <returns>The files in reference numbering.</returns>
    public static NumberedEpisodes Apply(
        EpisodeNumberingMode mode, IReadOnlyList<SeasonMapping> table, IReadOnlyList<OwnedEpisode> owned, IReadOnlyList<ReferenceEpisode> reference)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(owned);
        ArgumentNullException.ThrowIfNull(reference);
        var regular = owned.Where(o => o.Season > 0).ToList();
        return mode switch
        {
            EpisodeNumberingMode.Titles => ByTitles(regular, reference),
            EpisodeNumberingMode.Order => InOrder(regular, reference),
            EpisodeNumberingMode.SeasonTable => new NumberedEpisodes([.. regular.Select(o => ByTable(o, table))], 0),
            _ => new NumberedEpisodes(owned, 0),
        };
    }

    /// <summary>
    /// Follows a reference that numbers each half of a two-part episode on its own (TVmaze: a double episode is two numbers, where the
    /// user's file — and TMDB — may have one): a single-episode file of double length (≥ <see cref="SeriesGapPolicy.DoubleLengthFactor"/> × one
    /// episode — the shorter of the reference's runtime and the median of the season's files, as TVmaze gives a sitcom's 30-minute slot)
    /// covers its number and the next. When the user's next file has that next number (the files count the double episode as one), every
    /// later file of the season moves up by one — while the season has more reference episodes than the files reach; when the user skipped
    /// the number (the files already count it as two), nothing moves. File-number mode only (titles and in-order place the files already).
    /// </summary>
    /// <param name="numbered">The files in file numbering.</param>
    /// <param name="reference">The reference episodes (regular seasons).</param>
    /// <returns>The files in the reference's numbering.</returns>
    public static NumberedEpisodes FollowSplitTwoParters(NumberedEpisodes numbered, IReadOnlyList<ReferenceEpisode> reference)
    {
        ArgumentNullException.ThrowIfNull(numbered);
        ArgumentNullException.ThrowIfNull(reference);
        var result = new List<OwnedEpisode>(numbered.Episodes.Count);
        foreach (var season in numbered.Episodes.GroupBy(e => e.Season).OrderBy(g => g.Key))
        {
            if (season.Key <= 0)
            {
                result.AddRange(season);
                continue;
            }

            var episodes = reference.Where(e => e.Season == season.Key).ToDictionary(e => e.Number);
            var highest = episodes.Count > 0 ? episodes.Keys.Max() : 0;
            var files = season.OrderBy(e => e.FirstNumber).ToList();
            var numbers = files.SelectMany(e => Enumerable.Range(e.FirstNumber, Math.Max(1, e.LastNumber - e.FirstNumber + 1))).ToHashSet();
            var typical = Median(files.Where(e => e.FirstNumber == e.LastNumber).Select(e => e.DurationSeconds).OfType<double>().ToList());
            var shift = 0;
            foreach (var file in files)
            {
                var first = file.FirstNumber + shift;
                var last = file.LastNumber + shift;
                if (file.FirstNumber == file.LastNumber && file.DurationSeconds is { } seconds && episodes.TryGetValue(first, out var half) &&
                    episodes.ContainsKey(first + 1) && IsDouble(seconds, half.RuntimeMinutes, typical))
                {
                    if (numbers.Contains(file.FirstNumber + 1))
                    {
                        // The files count the double episode as one: it covers two numbers and the later files move up — if there is room.
                        if (files[^1].LastNumber + shift < highest)
                        {
                            last = first + 1;
                            shift++;
                        }
                    }
                    else
                    {
                        // The user skipped the next number: the files already count the halves as two; the double file holds both.
                        last = first + 1;
                    }
                }

                result.Add(file with { FirstNumber = first, LastNumber = last });
            }
        }

        return new NumberedEpisodes(result, numbered.UnplacedFiles);
    }

    private static bool IsDouble(double seconds, int? runtimeMinutes, double? typicalSeconds)
    {
        double?[] candidates = [runtimeMinutes is > 0 ? runtimeMinutes.Value * 60.0 : null, typicalSeconds is > 0 ? typicalSeconds : null];
        var known = candidates.OfType<double>().ToList();
        return known.Count > 0 && seconds >= SeriesGapPolicy.DoubleLengthFactor * known.Min();
    }

    private static double? Median(List<double> values)
    {
        if (values.Count == 0)
        {
            return null;
        }

        values.Sort();
        return values.Count % 2 == 1 ? values[values.Count / 2] : (values[(values.Count / 2) - 1] + values[values.Count / 2]) / 2;
    }

    /// <summary>Checks a season table.</summary>
    /// <param name="table">The rows.</param>
    /// <exception cref="DomainException">A number is out of range, a row is duplicated or there are too many rows.</exception>
    public static void Validate(IReadOnlyList<SeasonMapping> table)
    {
        ArgumentNullException.ThrowIfNull(table);
        if (table.Count > MaxTableRows)
        {
            throw new DomainException($"A season table has at most {MaxTableRows} rows.");
        }

        foreach (var row in table)
        {
            if (row.LocalSeason is < 1 or > 999 || row.ReferenceSeason is < 1 or > 999 || row.LocalFromEpisode is < 1 or > 9999 ||
                row.ReferenceFromEpisode is < 1 or > 9999)
            {
                throw new DomainException("Seasons are 1–999 and episodes 1–9999 in a season table.");
            }
        }

        if (table.GroupBy(r => (r.LocalSeason, r.LocalFromEpisode)).Any(g => g.Count() > 1))
        {
            throw new DomainException("A season table has one row per season and first episode.");
        }
    }

    /// <summary>Normalises an episode title for comparison (as show titles, see <see cref="ShowMatchPolicy.Normalize"/>).</summary>
    /// <param name="title">The title.</param>
    /// <returns>The comparison keys: the whole title, the title without bracketed parts and the bracketed part.</returns>
    public static IReadOnlyList<string> TitleKeys(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return [];
        }

        var keys = new List<string> { ShowMatchPolicy.Normalize(title) };
        var open = title.IndexOfAny(['(', '[']);
        if (open > 0)
        {
            keys.Add(ShowMatchPolicy.Normalize(title[..open]));
            keys.Add(ShowMatchPolicy.Normalize(title[open..]));
        }

        return [.. keys.Where(k => k.Length > 0 && !IsGeneric(k)).Distinct()];
    }

    private static OwnedEpisode ByTable(OwnedEpisode file, IReadOnlyList<SeasonMapping> table)
    {
        var row = table
            .Where(r => r.LocalSeason == file.Season && r.LocalFromEpisode <= file.FirstNumber)
            .MaxBy(r => r.LocalFromEpisode);
        if (row is null)
        {
            return file;
        }

        var first = row.ReferenceFromEpisode + (file.FirstNumber - row.LocalFromEpisode);
        return file with { Season = row.ReferenceSeason, FirstNumber = first, LastNumber = first + (file.LastNumber - file.FirstNumber) };
    }

    private static NumberedEpisodes ByTitles(List<OwnedEpisode> files, IReadOnlyList<ReferenceEpisode> reference)
    {
        // Titles the reference uses once only (a repeated one cannot identify an episode).
        var named = reference
            .Where(e => e.Season > 0)
            .SelectMany(e => TitleKeys(e.Name).Take(1).Select(key => (Key: key, Episode: e)))
            .GroupBy(x => x.Key, StringComparer.Ordinal)
            .Where(g => g.Count() == 1)
            .ToDictionary(g => g.Key, g => g.Single().Episode, StringComparer.Ordinal);

        var placed = new List<OwnedEpisode>();
        var unplaced = 0;
        foreach (var file in files)
        {
            var match = FindByTitle(TitleKeys(file.Title), named);
            if (match is null)
            {
                unplaced++;
                continue;
            }

            placed.Add(file with { Season = match.Season, FirstNumber = match.Number, LastNumber = match.Number + (file.LastNumber - file.FirstNumber) });
        }

        return new NumberedEpisodes(placed, unplaced);
    }

    private static ReferenceEpisode? FindByTitle(IReadOnlyList<string> keys, Dictionary<string, ReferenceEpisode> named)
    {
        foreach (var key in keys)
        {
            if (named.TryGetValue(key, out var exact))
            {
                return exact;
            }
        }

        // A near-equal title (a typo, a missing word) counts only when no other title comes as close. Titles whose lengths differ
        // by more than the allowed edits cannot reach the threshold — skipped before the costly distance.
        var best = keys.Take(2)
            .SelectMany(key => named
                .Where(n => Math.Abs(n.Key.Length - key.Length) <= (1 - TitleSimilarity) * Math.Max(n.Key.Length, key.Length))
                .Select(n => (Similarity: ShowMatchPolicy.SimilarityOfNormalized(key, n.Key), n.Value)))
            .Where(x => x.Similarity >= TitleSimilarity)
            .OrderByDescending(x => x.Similarity)
            .Take(2)
            .ToList();
        return best.Count == 1 || (best.Count == 2 && (best[0].Value == best[1].Value || best[0].Similarity > best[1].Similarity))
            ? best[0].Value
            : null;
    }

    private static NumberedEpisodes InOrder(List<OwnedEpisode> files, IReadOnlyList<ReferenceEpisode> reference)
    {
        var slots = reference.Where(e => e.Season > 0).OrderBy(e => e.Season).ThenBy(e => e.Number).ToList();
        var placed = new List<OwnedEpisode>();
        var unplaced = 0;
        var index = 0;
        foreach (var file in files.DistinctBy(f => (f.Season, f.FirstNumber, f.LastNumber)).OrderBy(f => f.Season).ThenBy(f => f.FirstNumber))
        {
            if (index >= slots.Count)
            {
                unplaced++;
                continue;
            }

            var span = Math.Max(1, file.LastNumber - file.FirstNumber + 1);
            var duration = span > 1 ? file.DurationSeconds / span : file.DurationSeconds;
            for (var k = 0; k < span && index < slots.Count; k++, index++)
            {
                placed.Add(file with { Season = slots[index].Season, FirstNumber = slots[index].Number, LastNumber = slots[index].Number, DurationSeconds = duration });
            }
        }

        return new NumberedEpisodes(placed, unplaced);
    }

    private static bool IsGeneric(string key)
    {
        var words = key.Split(' ');
        return words.All(w => w.All(char.IsDigit)) ||
               (words.Length == 2 && words[1].All(char.IsDigit) && words[0] is "episode" or "ep" or "chapter" or "part" or "epizoda" or "folge" or "episodio");
    }
}

/// <summary>
/// When several folders of the catalogue are linked to the same reference show (one folder per season, e.g. <em>Orrery - The
/// Long Orbit</em> and <em>Orrery - Other Suns</em> = seasons 1 and 2 of TMDB's <em>Orrery</em>), decides which
/// reference seasons each folder answers for, so that a season kept in one folder is not missing in the other: a
/// season belongs to every folder that has an episode of it; a season nobody has belongs to the folder(s) with the nearest
/// earlier season, else the nearest later one. One folder answers for every season. Pure.
/// </summary>
public static class SharedReferencePolicy
{
    /// <summary>Splits the reference seasons.</summary>
    /// <param name="ownedSeasons">For each folder, the reference seasons it has episodes of (in reference numbering).</param>
    /// <param name="referenceSeasons">The seasons of the reference show.</param>
    /// <returns>For each folder (same order), the seasons it answers for.</returns>
    public static IReadOnlyList<IReadOnlySet<int>> SplitSeasons(IReadOnlyList<IReadOnlySet<int>> ownedSeasons, IReadOnlyCollection<int> referenceSeasons)
    {
        ArgumentNullException.ThrowIfNull(ownedSeasons);
        ArgumentNullException.ThrowIfNull(referenceSeasons);
        var all = referenceSeasons.Distinct().Order().ToList();
        if (ownedSeasons.Count <= 1 || ownedSeasons.All(s => s.Count == 0))
        {
            return [.. ownedSeasons.Select(_ => (IReadOnlySet<int>)all.ToHashSet())];
        }

        var result = ownedSeasons.Select(_ => new HashSet<int>()).ToList();
        foreach (var season in all)
        {
            var owners = Enumerable.Range(0, ownedSeasons.Count).Where(i => ownedSeasons[i].Contains(season)).ToList();
            if (owners.Count == 0)
            {
                owners = Nearest(ownedSeasons, s => s < season, descending: true);
            }

            if (owners.Count == 0)
            {
                owners = Nearest(ownedSeasons, s => s > season, descending: false);
            }

            foreach (var i in owners)
            {
                result[i].Add(season);
            }
        }

        return result;
    }

    private static List<int> Nearest(IReadOnlyList<IReadOnlySet<int>> ownedSeasons, Func<int, bool> side, bool descending)
    {
        var closest = Enumerable.Range(0, ownedSeasons.Count)
            .Select(i => (Index: i, Seasons: ownedSeasons[i].Where(side).ToList()))
            .Where(x => x.Seasons.Count > 0)
            .Select(x => (x.Index, Season: descending ? x.Seasons.Max() : x.Seasons.Min()))
            .ToList();
        if (closest.Count == 0)
        {
            return [];
        }

        var target = descending ? closest.Max(x => x.Season) : closest.Min(x => x.Season);
        return [.. closest.Where(x => x.Season == target).Select(x => x.Index)];
    }
}
