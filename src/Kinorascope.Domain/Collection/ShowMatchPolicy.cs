using System.Globalization;
using System.Text;

namespace Kinorascope.Domain.Collection;

/// <summary>Result of the automatic matching of one show.</summary>
/// <param name="State"><see cref="ShowMatchState.Matched"/>, <see cref="ShowMatchState.NeedsConfirmation"/> or <see cref="ShowMatchState.NotFound"/>.</param>
/// <param name="Match">The accepted candidate (matched state only).</param>
/// <param name="Candidates">Candidates for the user (needs-confirmation state only).</param>
public sealed record ShowMatchDecision(ShowMatchState State, ShowCandidate? Match, IReadOnlyList<ShowCandidate> Candidates);

/// <summary>
/// Matches a show of the catalogue (title + year from its folder) against search hits of the reference database:
/// normalised-title similarity (name or original name) and the first-air year within ± 1. Only a clear winner is
/// accepted; a close second candidate of the same year (e.g. a web companion series) or a weak title leaves the decision to
/// the user. Pure.
/// </summary>
public static class ShowMatchPolicy
{
    /// <summary>Similarity from which a year-matching candidate is accepted automatically.</summary>
    public const double AcceptSimilarity = 0.85;

    /// <summary>A second year-matching candidate this close to the best one makes the match ambiguous.</summary>
    public const double AmbiguityMargin = 0.08;

    /// <summary>Similarity of a title that contains the other one as whole words (e.g. <c>Fenwick M.D</c> / <c>Fenwick</c>).</summary>
    public const double ContainmentSimilarity = 0.86;

    /// <summary>How many candidates are kept for the user.</summary>
    public const int MaxCandidates = 5;

    /// <summary>Decides the match.</summary>
    /// <param name="title">Show title of the catalogue.</param>
    /// <param name="year">Show year of the catalogue.</param>
    /// <param name="hits">Search hits in the order of the reference database.</param>
    /// <returns>The decision.</returns>
    public static ShowMatchDecision Decide(string title, int? year, IReadOnlyList<ShowSearchHit> hits) =>
        Decide(year, hits, hit => Math.Max(Similarity(title, hit.Name), Similarity(title, hit.OriginalName)));

    /// <summary>Decides the match with a given title similarity (films compare several forms of a title).</summary>
    /// <param name="year">Year of the catalogue.</param>
    /// <param name="hits">Search hits in the order of the reference database.</param>
    /// <param name="similarity">Similarity 0–1 of a hit to the catalogue's title.</param>
    /// <returns>The decision.</returns>
    public static ShowMatchDecision Decide(int? year, IReadOnlyList<ShowSearchHit> hits, Func<ShowSearchHit, double> similarity)
    {
        ArgumentNullException.ThrowIfNull(hits);
        ArgumentNullException.ThrowIfNull(similarity);
        if (hits.Count == 0)
        {
            return new ShowMatchDecision(ShowMatchState.NotFound, null, []);
        }

        var scored = hits
            .Select((hit, rank) => (Hit: hit, Rank: rank, Similarity: similarity(hit), Year: hit.FirstAirDate?.Year))
            .ToList();
        var yearMatches = scored
            .Where(s => year is null || (s.Year is { } y && Math.Abs(y - year.Value) <= 1))
            .OrderByDescending(s => s.Similarity)
            .ThenBy(s => s.Rank)
            .ToList();
        var candidates = (yearMatches.Count > 0 ? yearMatches : scored.OrderByDescending(s => s.Similarity).ThenBy(s => s.Rank).ToList())
            .Take(MaxCandidates)
            .Select(s => new ShowCandidate(s.Hit.ExternalId, s.Hit.Name, s.Year, Math.Round(s.Similarity, 3)))
            .ToList();

        if (yearMatches.Count > 0 && year is not null)
        {
            var best = yearMatches[0];
            var ambiguous = yearMatches.Skip(1).Any(s => s.Similarity >= best.Similarity - AmbiguityMargin);
            if (best.Similarity >= AcceptSimilarity && !ambiguous)
            {
                return new ShowMatchDecision(ShowMatchState.Matched, candidates[0], []);
            }
        }

        return new ShowMatchDecision(ShowMatchState.NeedsConfirmation, null, candidates);
    }

    /// <summary>
    /// Title similarity 0–1 of two normalised titles: 1 for equal titles, <see cref="ContainmentSimilarity"/> when one
    /// contains the other as whole words, otherwise 1 − Levenshtein distance / longer length.
    /// </summary>
    /// <param name="a">First title.</param>
    /// <param name="b">Second title.</param>
    /// <returns>The similarity.</returns>
    public static double Similarity(string? a, string? b) => SimilarityOfNormalized(Normalize(a), Normalize(b));

    /// <summary><see cref="Similarity"/> of two titles already passed through <see cref="Normalize"/>.</summary>
    /// <param name="x">First normalised title.</param>
    /// <param name="y">Second normalised title.</param>
    /// <returns>The similarity.</returns>
    internal static double SimilarityOfNormalized(string x, string y)
    {
        if (x.Length == 0 || y.Length == 0)
        {
            return 0;
        }

        if (x == y)
        {
            return 1;
        }

        var ratio = EditSimilarity(x, y);
        var contains = $" {x} ".Contains($" {y} ", StringComparison.Ordinal) || $" {y} ".Contains($" {x} ", StringComparison.Ordinal);
        return contains ? Math.Max(ratio, ContainmentSimilarity) : ratio;
    }

    /// <summary>1 − Levenshtein distance / longer length of two normalised titles (no containment).</summary>
    /// <param name="x">First normalised title.</param>
    /// <param name="y">Second normalised title.</param>
    /// <returns>The similarity.</returns>
    internal static double EditSimilarity(string x, string y) =>
        x.Length == 0 || y.Length == 0 ? 0 : 1.0 - ((double)Levenshtein(x, y) / Math.Max(x.Length, y.Length));

    /// <summary>
    /// Normalises a title for comparison: lower case, compatibility characters in their plain form (<c>³</c> → <c>3</c>, ligatures),
    /// diacritics removed (<c>š</c> → <c>s</c>), <c>&amp;</c> → <c>and</c>, punctuation to spaces, a leading article
    /// (<c>the</c>) dropped.
    /// </summary>
    /// <param name="title">The title.</param>
    /// <returns>The normalised title.</returns>
    public static string Normalize(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return string.Empty;
        }

        // A number sign such as ½ or ³ stands apart (5½ = 5 1/2, [MURK]³ = [MURK] 3 — the evaluation against Plex).
        var spaced = new StringBuilder(title.Length + 4);
        foreach (var c in title)
        {
            _ = CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.OtherNumber ? spaced.Append(' ').Append(c).Append(' ') : spaced.Append(c);
        }

        var decomposed = spaced.ToString().Replace("&", " and ", StringComparison.Ordinal).Normalize(NormalizationForm.FormKD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(c);
            if (category == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            builder.Append(char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : ' ');
        }

        var words = builder.ToString().Replace('đ', 'd').Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (words.Count > 1 && words[0] == "the")
        {
            words.RemoveAt(0);
        }

        return string.Join(' ', words);
    }

    private static int Levenshtein(string a, string b)
    {
        var previous = new int[b.Length + 1];
        var current = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++)
        {
            previous[j] = j;
        }

        for (var i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + cost);
            }

            (previous, current) = (current, previous);
        }

        return previous[b.Length];
    }
}
