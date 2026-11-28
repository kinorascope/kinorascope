namespace Kinorascope.Domain.Collection;

/// <summary>How old the TMDB data a show, a film or a film series holds is (<see cref="TmdbDataAgePolicy"/>).</summary>
public enum TmdbDataAge
{
    /// <summary>No TMDB data is held (never read, or removed).</summary>
    None = 0,

    /// <summary>Younger than five and a half months.</summary>
    Fresh = 1,

    /// <summary>Five and a half months old: refreshed in the background, and tried again for up to <see cref="TmdbDataAgePolicy.RemovalGrace"/>.</summary>
    RefreshDue = 2,

    /// <summary>Not refreshed by <see cref="TmdbDataAgePolicy.RemovalDueAtUtc"/> (within six months): removed.</summary>
    RemovalDue = 3,
}

/// <summary>How the TMDB data of a show or a film is read again.</summary>
public enum TmdbRefreshWay
{
    /// <summary>It cannot be (nothing linked to read, or the user's decision waits).</summary>
    None = 0,

    /// <summary>The linked TMDB entry is read again (the show with its episodes, the film's details).</summary>
    Read = 1,

    /// <summary>The search is run again (the candidates waiting for the user's confirmation are TMDB's answer too).</summary>
    Search = 2,
}

/// <summary>
/// TMDB's API terms forbid caching anything obtained from TMDB for longer than six months. TMDB data that is five and a half months
/// old (<see cref="RefreshAfterMonths"/> + <see cref="RefreshAfterDays"/>) is refreshed automatically; when that is not possible (no key,
/// TMDB unreachable, the entry gone from TMDB) it is tried again for up to <see cref="RemovalGrace"/> — never past a day before six months —
/// then only that show's, film's or series' TMDB data is removed. TMDB ids and the user's choices are never removed. The age of a row is the time of the oldest TMDB answer it
/// still holds (<see cref="TrackedShow.TmdbDataObtainedAtUtc"/>, <see cref="TrackedFilm.TmdbDataObtainedAtUtc"/>,
/// <see cref="FilmCollection.TmdbDataObtainedAtUtc"/>). Pure.
/// </summary>
public static class TmdbDataAgePolicy
{
    /// <summary>TMDB data is refreshed when it is this many calendar months and <see cref="RefreshAfterDays"/> days old (five and a half months).</summary>
    public const int RefreshAfterMonths = 5;

    /// <summary>The days after <see cref="RefreshAfterMonths"/> calendar months at which TMDB data is refreshed.</summary>
    public const int RefreshAfterDays = 15;

    /// <summary>TMDB's limit: nothing obtained from TMDB is kept for longer than this many calendar months.</summary>
    public const int TmdbLimitMonths = 6;

    /// <summary>
    /// How long a refresh is tried before the data is removed — at most: the removal comes a day before <see cref="TmdbLimitMonths"/>
    /// months at the latest (a February makes five and a half months plus 14 days longer than six months), so that even a daily run that
    /// fails every time removes the data within TMDB's limit (the owner, 2026-11-22: refresh at five and a half months).
    /// </summary>
    public static readonly TimeSpan RemovalGrace = TimeSpan.FromDays(14);

    /// <summary>Returns when data obtained at a time is due to be refreshed.</summary>
    /// <param name="obtainedAtUtc">When the data was obtained from TMDB (UTC).</param>
    /// <returns>The time (UTC).</returns>
    public static DateTime RefreshDueAtUtc(DateTime obtainedAtUtc) =>
        obtainedAtUtc >= DateTime.MaxValue.AddMonths(-TmdbLimitMonths - 1)
            ? DateTime.MaxValue
            : obtainedAtUtc.AddMonths(RefreshAfterMonths).AddDays(RefreshAfterDays);

    /// <summary>
    /// Returns when data obtained at a time is removed unless it was refreshed by then: <see cref="RemovalGrace"/> after the refresh was due,
    /// but no later than a day before <see cref="TmdbLimitMonths"/> calendar months.
    /// </summary>
    /// <param name="obtainedAtUtc">When the data was obtained from TMDB (UTC).</param>
    /// <returns>The time (UTC).</returns>
    public static DateTime RemovalDueAtUtc(DateTime obtainedAtUtc)
    {
        var refresh = RefreshDueAtUtc(obtainedAtUtc);
        if (refresh == DateTime.MaxValue)
        {
            return DateTime.MaxValue;
        }

        var limit = obtainedAtUtc.AddMonths(TmdbLimitMonths).AddDays(-1);
        var removal = refresh + RemovalGrace;
        return removal < limit ? removal : limit;
    }

    /// <summary>Decides the age of data obtained at a time.</summary>
    /// <param name="obtainedAtUtc">When the oldest TMDB answer held was obtained, or <see langword="null"/> when none is held.</param>
    /// <param name="nowUtc">Now (UTC).</param>
    /// <returns>The age.</returns>
    public static TmdbDataAge Evaluate(DateTime? obtainedAtUtc, DateTime nowUtc)
    {
        if (obtainedAtUtc is not { } obtained)
        {
            return TmdbDataAge.None;
        }

        return nowUtc >= RemovalDueAtUtc(obtained) ? TmdbDataAge.RemovalDue
            : nowUtc >= RefreshDueAtUtc(obtained) ? TmdbDataAge.RefreshDue
            : TmdbDataAge.Fresh;
    }

    /// <summary>Decides the age of a show's TMDB data.</summary>
    /// <param name="show">The show.</param>
    /// <param name="nowUtc">Now (UTC).</param>
    /// <returns>The age.</returns>
    public static TmdbDataAge Evaluate(TrackedShow show, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(show);
        return Evaluate(show.TmdbDataObtainedAtUtc, nowUtc);
    }

    /// <summary>Decides the age of a film's TMDB data.</summary>
    /// <param name="film">The film.</param>
    /// <param name="nowUtc">Now (UTC).</param>
    /// <returns>The age.</returns>
    public static TmdbDataAge Evaluate(TrackedFilm film, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(film);
        return Evaluate(film.TmdbDataObtainedAtUtc, nowUtc);
    }

    /// <summary>Decides the age of a film series' TMDB data.</summary>
    /// <param name="collection">The series.</param>
    /// <param name="nowUtc">Now (UTC).</param>
    /// <returns>The age.</returns>
    public static TmdbDataAge Evaluate(FilmCollection collection, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(collection);
        return Evaluate(collection.TmdbDataObtainedAtUtc, nowUtc);
    }

    /// <summary>Returns whether data of this age is refreshed now (also data past its removal time: the refresh is tried first).</summary>
    /// <param name="age">The age.</param>
    /// <returns><see langword="true"/> when due.</returns>
    public static bool IsRefreshDue(TmdbDataAge age) => age is TmdbDataAge.RefreshDue or TmdbDataAge.RemovalDue;

    /// <summary>Returns how a show's TMDB data is read again: the linked show, or the search of a show waiting for the user's confirmation.</summary>
    /// <param name="show">The show.</param>
    /// <returns>The way.</returns>
    public static TmdbRefreshWay RefreshWay(TrackedShow show)
    {
        ArgumentNullException.ThrowIfNull(show);
        return show.IsLinked ? TmdbRefreshWay.Read
            : show.MatchState == ShowMatchState.NeedsConfirmation && show.Candidates.Count > 0 ? TmdbRefreshWay.Search
            : TmdbRefreshWay.None;
    }

    /// <summary>
    /// Returns how a film's TMDB data is read again: the linked film's details, or the search of a film waiting for the user's
    /// confirmation — never of a film the user rejected (<i>Not this film</i>).
    /// </summary>
    /// <param name="film">The film.</param>
    /// <returns>The way.</returns>
    public static TmdbRefreshWay RefreshWay(TrackedFilm film)
    {
        ArgumentNullException.ThrowIfNull(film);
        return film.IsLinked ? TmdbRefreshWay.Read
            : film.MatchState == ShowMatchState.NeedsConfirmation && film.MatchSource != FilmMatchSource.Owner && film.Candidates.Count > 0 ? TmdbRefreshWay.Search
            : TmdbRefreshWay.None;
    }
}
