using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Common;

namespace Kinorascope.Domain.Collection;

/// <summary>What a film of a series is for the user.</summary>
public enum FilmPartState
{
    /// <summary>A present film of the libraries is matched to it.</summary>
    Owned = 0,

    /// <summary>Released and not in the libraries — a gap.</summary>
    Missing = 1,

    /// <summary>Not released yet (no date or a future date) — listed apart, never a gap.</summary>
    Upcoming = 2,

    /// <summary>The user ignores it.</summary>
    Ignored = 3,
}

/// <summary>One of the user's films matched to a film of a series (shown with the source, <i>Not this film</i>).</summary>
/// <param name="FilmKey">The film key (<see cref="FilmSeriesPolicy.Key"/>).</param>
/// <param name="Title">Title as the catalogue has it.</param>
/// <param name="Year">Year as the catalogue has it.</param>
/// <param name="Libraries">The libraries holding it.</param>
/// <param name="Source">Where the match came from.</param>
public sealed record OwnedPartFilm(string FilmKey, string Title, int? Year, IReadOnlyList<string> Libraries, LinkSource Source);

/// <summary>One film of a series and what it is for the user.</summary>
/// <param name="Part">The film as TMDB lists it.</param>
/// <param name="State">Owned, missing, upcoming or ignored.</param>
/// <param name="Films">The user's films matched to it, when owned.</param>
public sealed record FilmSeriesPart(SeriesPart Part, FilmPartState State, IReadOnlyList<OwnedPartFilm> Films)
{
    /// <summary>Gets the libraries holding it, when owned.</summary>
    public IReadOnlyList<string> Libraries => [.. Films.SelectMany(film => film.Libraries).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
}

/// <summary>A film series with its films (computed live).</summary>
/// <param name="Service">The series' service.</param>
/// <param name="CollectionId">The series' id at its service.</param>
/// <param name="Name">Name.</param>
/// <param name="IsIgnored">Whether the user ignores the whole series.</param>
/// <param name="Parts">The films in release order.</param>
public sealed record FilmSeriesLine(ServiceId Service, string CollectionId, string Name, bool IsIgnored, IReadOnlyList<FilmSeriesPart> Parts)
{
    /// <summary>Gets the films owned.</summary>
    public int Owned => Parts.Count(part => part.State == FilmPartState.Owned);

    /// <summary>Gets the films missing (released, not owned, not ignored).</summary>
    public int Missing => Parts.Count(part => part.State == FilmPartState.Missing);

    /// <summary>Gets the films not released yet.</summary>
    public int Upcoming => Parts.Count(part => part.State == FilmPartState.Upcoming);

    /// <summary>Gets the films that count (owned and missing — not the upcoming or ignored ones).</summary>
    public int Counted => Owned + Missing;

    /// <summary>Gets a value indicating whether the series has gaps the user wants to see.</summary>
    public bool HasGaps => !IsIgnored && Missing > 0;
}

/// <summary>
/// Film series gaps from TMDB collections. A film of the libraries is known by its
/// title key and year (<see cref="DuplicatePolicy.TitleKey"/>, the same film in DivX and HD once); it is matched on TMDB by the series'
/// rule (<see cref="ShowMatchPolicy"/>); its collection's films are owned, missing, upcoming or ignored. Pure.
/// </summary>
public static partial class FilmSeriesPolicy
{
    /// <summary>A collection is read again when older than this.</summary>
    public static readonly TimeSpan CollectionMaxAge = TimeSpan.FromDays(30);

    /// <summary>Returns the key of a film: its title key and year.</summary>
    /// <param name="title">Title.</param>
    /// <param name="year">Year.</param>
    /// <returns>The key.</returns>
    public static string Key(string title, int? year) => $"{DuplicatePolicy.TitleKey(title)}|{year}";

    /// <summary>
    /// Decides the TMDB match of a film by the series' rule (similarity, year ±1, no near-equal second hit). A title is compared
    /// in its forms (<see cref="TitleForms"/>): the full titles by similarity, the other forms only when equal (<c>[Murk] 1</c> =
    /// <c>[MURK]</c>). The exact year wins first only with an equal title (<i>Wardline</i> 2009 is not <i>Wardline of Terror</i>
    /// 2009 when <i>Wardline</i> 2010 exists).
    /// </summary>
    /// <param name="title">Title from the catalogue.</param>
    /// <param name="year">Year from the catalogue.</param>
    /// <param name="hits">TMDB search hits in TMDB's order.</param>
    /// <returns>The decision (a candidate's <c>Name</c> is the film's title, <c>FirstAirYear</c> its release year).</returns>
    public static ShowMatchDecision Decide(string title, int? year, IReadOnlyList<FilmSearchHit> hits)
    {
        ArgumentNullException.ThrowIfNull(hits);
        var forms = Forms(title);
        double Similarity(ShowSearchHit hit) => Math.Max(Similar(forms, hit.Name), Similar(forms, hit.OriginalName));

        // Films of the same title one year apart are common (Saltmarsh 2008 / 2009): an equal title of the exact year wins first.
        if (year is { } exactYear)
        {
            var exact = hits.Where(hit => hit.ReleaseDate?.Year == exactYear).ToList();
            if (exact.Count > 0 && ShowMatchPolicy.Decide(year, Hits(exact), Similarity) is { State: ShowMatchState.Matched, Match.Similarity: >= 1 } certain)
            {
                return certain;
            }
        }

        return ShowMatchPolicy.Decide(year, Hits(hits), Similarity);
    }

    /// <summary>
    /// Returns the forms of a title that name the same film: the title (initials with dots joined — <c>300 K.P.H</c> =
    /// <c>300 KPH</c>), <c>Part 3</c> as <c>3</c>, and a first part without its number (<c>[Murk] 1</c>, <c>Gorse I</c>,
    /// <c>Gallowmere The 9th Part 1</c>, <c>Venture K - Part 1</c> — TMDB lists first parts without one).
    /// </summary>
    /// <param name="title">The title.</param>
    /// <returns>The distinct forms, the title first.</returns>
    public static IReadOnlyList<string> TitleForms(string title)
    {
        ArgumentNullException.ThrowIfNull(title);
        var compact = CompactInitials(title).Trim();
        var numbered = Numbered(compact);
        var first = FirstPartNumber().Replace(numbered, string.Empty).Trim();
        return [.. new[] { compact, numbered, first }.Where(form => form.Length > 0).Distinct(StringComparer.Ordinal)];
    }

    /// <summary>
    /// Returns the further searches for a film the full title did not find for certain: its other forms
    /// (<see cref="TitleForms"/>), then the part before the first and after the last <c> - </c> (<c>Ashfall Planet - A Chronicle Of The
    /// Year 3000</c>, <c>Velmorski Dani, IV Deo - Tarnik Ovelan Brask</c>).
    /// </summary>
    /// <param name="title">The title.</param>
    /// <returns>The searches, without the title itself.</returns>
    public static IReadOnlyList<string> FurtherSearches(string title)
    {
        ArgumentNullException.ThrowIfNull(title);
        var forms = TitleForms(title);
        if (forms.Count == 0)
        {
            return [];
        }

        var searches = new List<string>(forms.Skip(1));
        var parts = forms[^1].Split(" - ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length > 1)
        {
            searches.Add(parts[0]);
            searches.Add(parts[^1]);
        }

        var own = ShowMatchPolicy.Normalize(forms[0]);
        return [.. searches
            .Where(search => ShowMatchPolicy.Normalize(search) is { Length: >= 2 } key && key != own)
            .DistinctBy(ShowMatchPolicy.Normalize, StringComparer.Ordinal)];
    }

    /// <summary>Joins initials written with dots into one word: <c>K.P.H</c> → <c>KPH</c>, <c>N.Y. Overtime</c> → <c>NY Overtime</c>.</summary>
    /// <param name="title">The title.</param>
    /// <returns>The title with joined initials.</returns>
    public static string CompactInitials(string title) =>
        string.IsNullOrEmpty(title) ? title : InitialDot().Replace(title, string.Empty);

    [System.Text.RegularExpressions.GeneratedRegex(@"(?<=(?:^|[\s(])(?:\p{L}\.)*\p{L})\.(?=\p{L}(?:\.|\b))", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex InitialDot();

    [System.Text.RegularExpressions.GeneratedRegex(@"\bPart\s+(?<n>\d+|[IVX]+|One)\b", System.Text.RegularExpressions.RegexOptions.CultureInvariant | System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex PartWord();

    [System.Text.RegularExpressions.GeneratedRegex(@"(?:\s+-)?\s+(?:1|I)$", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex FirstPartNumber();

    /// <summary>
    /// Returns how alike two film titles are (0–1): 1 when any of their forms are equal (<see cref="TitleForms"/> — <c>[Murk] 1</c> and
    /// <c>[MURK]</c>), otherwise the similarity of the full titles (<see cref="ShowMatchPolicy.Similarity"/>).
    /// </summary>
    /// <param name="a">One title.</param>
    /// <param name="b">The other title.</param>
    /// <returns>The similarity.</returns>
    public static double TitleSimilarity(string? a, string? b) => Similar(Forms(a), b);

    /// <summary>
    /// The normalised forms of a title, the full title first. TMDB's titles only get <c>Part N</c> → <c>N</c>: their first part's
    /// number is part of the title (<i>Pellham I</i> is not <i>Pellham</i> — the evaluation against Plex).
    /// </summary>
    private static List<string> Forms(string? title, bool owners = true)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return [];
        }

        var forms = owners ? TitleForms(title) : [CompactInitials(title).Trim(), Numbered(CompactInitials(title).Trim())];
        return [.. forms.Select(ShowMatchPolicy.Normalize).Where(form => form.Length > 0).Distinct(StringComparer.Ordinal)];
    }

    /// <summary><c>Part 3</c> → <c>3</c>, <c>Part One</c> → <c>1</c>.</summary>
    private static string Numbered(string title) =>
        PartWord().Replace(title, match => match.Groups["n"].Value.Equals("one", StringComparison.OrdinalIgnoreCase) ? "1" : match.Groups["n"].Value);

    /// <summary>
    /// Similarity of the full titles; 1 when any form of one equals any form of the other. A title that begins with the other one and
    /// goes on with a part's number (<i>The Four Lanterns - Part II - Morwenna</i> / <i>The Four Lanterns</i>, <i>Velmorski Dani, IV
    /// Deo - …</i> / <i>Velmorski dani</i>) is another part of the series: no containment, only the edit similarity.
    /// </summary>
    private static double Similar(List<string> forms, string? hitTitle)
    {
        var hitForms = Forms(hitTitle, owners: false);
        if (forms.Count == 0 || hitForms.Count == 0)
        {
            return 0;
        }

        if (hitForms.Any(forms.Contains))
        {
            return 1;
        }

        var (full, hit) = (forms[0], hitForms[0]);
        return IsAnotherPart(full, hit) || IsAnotherPart(hit, full)
            ? ShowMatchPolicy.EditSimilarity(full, hit)
            : ShowMatchPolicy.SimilarityOfNormalized(full, hit);
    }

    /// <summary>
    /// Whether <paramref name="longer"/> is <paramref name="start"/> followed by a part's mark: <c>part 2</c>, <c>vol 2</c>,
    /// <c>chapter ii</c>, <c>iv deo</c> (the user's Serbian titles). A number alone is not one (<i>Krugg 4 - Brother Krugg</i> is TMDB's
    /// <i>Krugg</i>, <i>Starlane - Episode IV - A Bright Comet</i> its <i>Starlane</i> — the evaluation against Plex).
    /// </summary>
    private static bool IsAnotherPart(string longer, string start)
    {
        if (!longer.StartsWith(start + " ", StringComparison.Ordinal))
        {
            return false;
        }

        var words = longer[(start.Length + 1)..].Split(' ', 3);
        return words.Length >= 2 &&
            ((words[0] is "part" or "vol" or "volume" or "chapter" && IsPartNumber(words[1])) || (IsPartNumber(words[0]) && words[1] is "deo" or "dio" or "part"));
    }

    /// <summary>A number 1–20 or a Roman numeral <c>i</c>–<c>xxxix</c>.</summary>
    private static bool IsPartNumber(string word) =>
        (int.TryParse(word, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number) && number is >= 1 and <= 20) ||
        (word.Length > 0 && RomanNumeral().IsMatch(word));

    [System.Text.RegularExpressions.GeneratedRegex(@"^x{0,3}(?:ix|iv|v?i{0,3})$", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex RomanNumeral();

    private static List<ShowSearchHit> Hits(IEnumerable<FilmSearchHit> hits) =>
        [.. hits.Select(hit => new ShowSearchHit(hit.ExternalId, hit.Title, hit.OriginalTitle, hit.ReleaseDate))];

    /// <summary>
    /// Returns a film's id from a media server (Plex) by the file paths of its copies: the TMDB id when every copy the
    /// server knows has the same one; else the IMDb id when they agree on it; otherwise none.
    /// </summary>
    /// <param name="files">The absolute paths of the film's files (every copy).</param>
    /// <param name="server">The server's films by file path (the caller compares paths ignoring case).</param>
    /// <returns>The id, or <see langword="null"/>.</returns>
    public static ServerFilmId? ServerId(IEnumerable<string> files, IReadOnlyDictionary<string, MediaServerFilm> server)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(server);
        var known = files.Select(file => server.TryGetValue(file, out var film) ? film : null).OfType<MediaServerFilm>().ToList();
        var tmdb = known.Select(film => film.TmdbId).OfType<int>().Distinct().ToList();
        if (tmdb.Count > 1)
        {
            return null;
        }

        if (tmdb.Count == 1)
        {
            return new ServerFilmId(tmdb[0], known.First(film => film.TmdbId == tmdb[0]).ImdbId);
        }

        var imdb = known.Select(film => film.ImdbId).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return imdb.Count == 1 ? new ServerFilmId(null, imdb[0]) : null;
    }

    /// <summary>
    /// Returns whether a film is checked: never checked, or linked but its details never read (or a failed check); a film not found
    /// and a film waiting for the user only with <i>Check all</i> (searched again — a better rule may find it); the user's
    /// decisions (not on TMDB, <i>Not this film</i>) never automatically; a read film only with <i>Check all</i>.
    /// </summary>
    /// <param name="link">The film's link to the service, or <see langword="null"/> when it has none yet.</param>
    /// <param name="checkAll">Whether the user chose <i>Check all</i>.</param>
    /// <returns><see langword="true"/> when due.</returns>
    public static bool IsDue(FilmLink? link, bool checkAll)
    {
        if (link is null)
        {
            return true;
        }

        return link.State switch
        {
            ShowMatchState.Unchecked => true,
            ShowMatchState.NotFound => checkAll,
            ShowMatchState.NeedsConfirmation => checkAll && link.Source != LinkSource.Owner,
            ShowMatchState.NotListed => false,
            // A film linked before runtimes were read gets its details once more.
            _ => checkAll || link.CheckedAtUtc is null || link.LastError is not null || (link.IsLinked && link.RuntimeMinutes is null),
        };
    }

    /// <summary>
    /// Returns whether the media server's id brings a film into the check: never for the user's decision; otherwise when
    /// the server's id is not the one the film was last matched from or tried with.
    /// </summary>
    /// <param name="film">The film.</param>
    /// <param name="service">The service the server's ids belong to (TMDB).</param>
    /// <param name="serverId">The server's id of the film, or <see langword="null"/>.</param>
    /// <returns><see langword="true"/> when due.</returns>
    public static bool IsServerDue(TrackedFilm film, ServiceId service, ServerFilmId? serverId)
    {
        ArgumentNullException.ThrowIfNull(film);
        return serverId is not null && film.LinkAt(service)?.IsOwnerDecision != true && !string.Equals(film.ServerKey, serverId.Key, StringComparison.Ordinal);
    }

    /// <summary>Returns whether a collection is read again (older than <see cref="CollectionMaxAge"/>, or <i>Check all</i>).</summary>
    /// <param name="collection">The collection.</param>
    /// <param name="checkAll">Whether the user chose <i>Check all</i>.</param>
    /// <param name="nowUtc">Now (UTC).</param>
    /// <returns><see langword="true"/> when due.</returns>
    public static bool IsStale(FilmCollection collection, bool checkAll, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(collection);
        return checkAll || nowUtc - collection.ReadAtUtc >= CollectionMaxAge;
    }

    /// <summary>Evaluates a series: every film owned (with the user's films), missing, upcoming or ignored.</summary>
    /// <param name="collection">The series.</param>
    /// <param name="owned">The user's films matched to each film id of the series' service.</param>
    /// <param name="today">Today (release dates are days).</param>
    /// <returns>The line.</returns>
    public static FilmSeriesLine Evaluate(FilmCollection collection, IReadOnlyDictionary<string, IReadOnlyList<OwnedPartFilm>> owned, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(collection);
        ArgumentNullException.ThrowIfNull(owned);
        var parts = collection.Parts.Select(part =>
        {
            if (owned.TryGetValue(part.Id, out var films) && films.Count > 0)
            {
                return new FilmSeriesPart(part, FilmPartState.Owned, films);
            }

            var state = collection.IgnoredParts.Contains(part.Id) ? FilmPartState.Ignored
                : part.ReleaseDate is not { } released || released > today ? FilmPartState.Upcoming
                : FilmPartState.Missing;
            return new FilmSeriesPart(part, state, []);
        }).ToList();
        return new FilmSeriesLine(collection.Service, collection.ExternalId, collection.Name, collection.IsIgnored, parts);
    }
}
