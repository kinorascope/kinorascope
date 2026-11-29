using System.Globalization;
using System.Text.RegularExpressions;
using Kinorascope.Domain.Collection;
using Kinorascope.Domain.Common;

namespace Kinorascope.Application.Collection;

/// <summary>Why a call to the reference database failed.</summary>
public enum MetadataFailureKind
{
    /// <summary>No key, or the key was rejected (HTTP 401) — every further call would fail too.</summary>
    Unauthorized = 0,

    /// <summary>The entry does not exist (HTTP 404).</summary>
    NotFound = 1,

    /// <summary>Network error, timeout, rate limit not lifted or a server error.</summary>
    Unavailable = 2,

    /// <summary>The answer could not be read.</summary>
    InvalidResponse = 3,
}

/// <summary>A failed call to the reference database.</summary>
public sealed class MetadataSourceException : Exception
{
    /// <summary>Initializes a new instance of the <see cref="MetadataSourceException"/> class.</summary>
    public MetadataSourceException()
    {
    }

    /// <summary>Initializes a new instance of the <see cref="MetadataSourceException"/> class.</summary>
    /// <param name="message">Message.</param>
    public MetadataSourceException(string message)
        : base(message)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="MetadataSourceException"/> class.</summary>
    /// <param name="message">Message.</param>
    /// <param name="innerException">Cause.</param>
    public MetadataSourceException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="MetadataSourceException"/> class.</summary>
    /// <param name="kind">Failure kind.</param>
    /// <param name="message">Message.</param>
    /// <param name="innerException">Cause.</param>
    public MetadataSourceException(MetadataFailureKind kind, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        Kind = kind;
    }

    /// <summary>Gets the failure kind.</summary>
    public MetadataFailureKind Kind { get; } = MetadataFailureKind.Unavailable;
}

/// <summary>
/// The reference database for films and their series (TMDB collections). Only film titles, years and ids are sent; nothing
/// about files or the user. Implementations throw <see cref="MetadataSourceException"/>.
/// </summary>
public interface IFilmMetadataSource
{
    /// <summary>Gets the service the source is (its links are stored under it).</summary>
    ServiceId Service { get; }

    /// <summary>Gets the source's name (TMDB).</summary>
    string Name { get; }

    /// <summary>Gets a value indicating whether the user's key is set.</summary>
    bool IsConfigured { get; }

    /// <summary>Searches films by title (and release year).</summary>
    /// <param name="title">Title.</param>
    /// <param name="year">Year, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The hits in the source's order.</returns>
    Task<IReadOnlyList<FilmSearchHit>> SearchFilmsAsync(string title, int? year, CancellationToken cancellationToken);

    /// <summary>Finds a film by its IMDb id.</summary>
    /// <param name="imdbId">IMDb id (<c>tt…</c>).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The film, or <see langword="null"/>.</returns>
    Task<FilmSearchHit?> FindFilmByImdbIdAsync(string imdbId, CancellationToken cancellationToken);

    /// <summary>Reads a film's details (the collection it belongs to).</summary>
    /// <param name="externalId">Film id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The film.</returns>
    Task<FilmReference> GetFilmAsync(int externalId, CancellationToken cancellationToken);

    /// <summary>Reads a collection with its films.</summary>
    /// <param name="collectionId">Collection id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The collection.</returns>
    Task<CollectionReference> GetCollectionAsync(int collectionId, CancellationToken cancellationToken);

    /// <summary>Returns a film's page.</summary>
    /// <param name="externalId">Film id.</param>
    /// <returns>The page.</returns>
    Uri FilmPage(int externalId);

    /// <summary>Returns a collection's page.</summary>
    /// <param name="collectionId">Collection id.</param>
    /// <returns>The page.</returns>
    Uri CollectionPage(int collectionId);
}

/// <summary>What reading the media server gave.</summary>
public enum MediaServerReadStatus
{
    /// <summary>Turned off in Settings.</summary>
    Off = 0,

    /// <summary>No database found on this PC.</summary>
    NotFound = 1,

    /// <summary>Read.</summary>
    Read = 2,

    /// <summary>Found but could not be read (the message says why).</summary>
    Failed = 3,
}

/// <summary>The films of the user's media server.</summary>
/// <param name="Status">What reading gave.</param>
/// <param name="Location">Where the database is (found or set), when known.</param>
/// <param name="Films">Its film files with their ids (empty unless read).</param>
/// <param name="Message">Why it could not be read.</param>
public sealed record MediaServerRead(MediaServerReadStatus Status, string? Location, IReadOnlyList<MediaServerFilm> Films, string? Message = null)
{
    /// <summary>Gets the film files with a TMDB id.</summary>
    public int WithTmdbId => Films.Count(film => film.TmdbId is not null);
}

/// <summary>
/// The user's media server (Plex Media Server on this PC): the films it matched and their external ids, by file path.
/// Read-only; never throws (a failure is a <see cref="MediaServerReadStatus.Failed"/> result).
/// </summary>
public interface IMediaServerLibrary
{
    /// <summary>Gets the server's name (Plex).</summary>
    string Name { get; }

    /// <summary>Reads the films (when turned on in Settings).</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>What was read.</returns>
    Task<MediaServerRead> ReadFilmsAsync(CancellationToken cancellationToken);

    /// <summary>Reads the films from a database path (or the one found automatically) whatever Settings say — Settings' <i>Test</i>.</summary>
    /// <param name="databasePath">The path the user typed, or <see langword="null"/> to find it.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>What was read.</returns>
    Task<MediaServerRead> ReadFilmsAsync(string? databasePath, CancellationToken cancellationToken);
}

/// <summary>Persistence of the films' TMDB matches (<see cref="TrackedFilm"/>).</summary>
public interface ITrackedFilmRepository
{
    /// <summary>Loads every tracked film.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The films.</returns>
    Task<IReadOnlyList<TrackedFilm>> GetAllAsync(CancellationToken cancellationToken);

    /// <summary>Adds a film.</summary>
    /// <param name="film">The film.</param>
    void Add(TrackedFilm film);
}

/// <summary>Persistence of the film series (<see cref="FilmCollection"/>).</summary>
public interface IFilmCollectionRepository
{
    /// <summary>Loads every series.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The series.</returns>
    Task<IReadOnlyList<FilmCollection>> GetAllAsync(CancellationToken cancellationToken);

    /// <summary>Adds a series.</summary>
    /// <param name="collection">The series.</param>
    void Add(FilmCollection collection);
}

/// <summary>
/// The reference database for series (TMDB). Only show titles, years and ids are sent; nothing about files or the
/// user. Implementations throw <see cref="MetadataSourceException"/>.
/// </summary>
public interface ISeriesMetadataSource
{
    /// <summary>Gets the service the source is (its links are stored under it).</summary>
    ServiceId Service { get; }

    /// <summary>Gets a value indicating whether an access key is configured.</summary>
    bool IsConfigured { get; }

    /// <summary>Gets the display name of the source (e.g. <c>TMDB</c>).</summary>
    string Name { get; }

    /// <summary>
    /// Gets a value indicating whether the source numbers each half of a two-part episode on its own (TVmaze) — a double-length file then
    /// covers two numbers (<see cref="EpisodeNumberingPolicy.FollowSplitTwoParters"/>).
    /// </summary>
    bool SplitsTwoPartEpisodes => false;

    /// <summary>Searches shows by title, optionally restricted to the first-air year.</summary>
    /// <param name="title">Title.</param>
    /// <param name="year">First-air year, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The hits in the source's order.</returns>
    Task<IReadOnlyList<ShowSearchHit>> SearchShowsAsync(string title, int? year, CancellationToken cancellationToken);

    /// <summary>Finds a show by its IMDb id.</summary>
    /// <param name="imdbId">IMDb id (<c>tt…</c>).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The show, or <see langword="null"/>.</returns>
    Task<ShowSearchHit?> FindByImdbIdAsync(string imdbId, CancellationToken cancellationToken);

    /// <summary>Downloads the show with every episode of its regular seasons.</summary>
    /// <param name="externalId">Id in the source.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The reference data.</returns>
    Task<ShowReference> GetShowAsync(int externalId, CancellationToken cancellationToken);

    /// <summary>Checks a key (the stored one, or a candidate typed in Settings) with one small call.</summary>
    /// <param name="candidateKey">A key to test instead of the stored one.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A short description of the result.</returns>
    Task<string> TestConnectionAsync(string? candidateKey, CancellationToken cancellationToken);

    /// <summary>Gets the public web page of a show.</summary>
    /// <param name="externalId">Id in the source.</param>
    /// <returns>The URL.</returns>
    Uri ShowPage(int externalId);
}

/// <summary>Persistence of tracked shows.</summary>
public interface ITrackedShowRepository
{
    /// <summary>Loads every tracked show (tracked for changes).</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The shows.</returns>
    Task<IReadOnlyList<TrackedShow>> GetAllAsync(CancellationToken cancellationToken);

    /// <summary>Adds a show.</summary>
    /// <param name="show">The show.</param>
    void Add(TrackedShow show);
}

/// <summary>Identity of a show in the catalogue: series library, title and year of the <c>Show (Year)</c> folder.</summary>
/// <param name="LibraryId">Series library.</param>
/// <param name="ShowTitle">Show title.</param>
/// <param name="ShowYear">Show year.</param>
public sealed record ShowKey(LibraryId LibraryId, string ShowTitle, int? ShowYear)
{
    /// <summary>Returns whether a tracked show has this key (title compared case-insensitively).</summary>
    /// <param name="show">The tracked show.</param>
    /// <returns><see langword="true"/> when it matches.</returns>
    public bool Matches(TrackedShow show)
    {
        ArgumentNullException.ThrowIfNull(show);
        return show.LibraryId == LibraryId && show.ShowYear == ShowYear && string.Equals(show.ShowTitle, ShowTitle, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>A show of the catalogue with its present, recognised episode files.</summary>
/// <param name="Key">Identity.</param>
/// <param name="LibraryName">Library name.</param>
/// <param name="Episodes">Episode files (multi-episode files cover a range).</param>
public sealed record OwnedShow(ShowKey Key, string LibraryName, IReadOnlyList<OwnedEpisode> Episodes);

/// <summary>Read-only view of the episodes in the catalogue.</summary>
public interface IOwnedEpisodeReadModel
{
    /// <summary>Returns every show of the series libraries with its present, recognised episode files.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The shows.</returns>
    Task<IReadOnlyList<OwnedShow>> GetOwnedShowsAsync(CancellationToken cancellationToken);
}

/// <summary>A link the user pasted to choose the reference entry of a show.</summary>
/// <param name="ExternalId">TMDB id (from a TMDB URL or a plain number).</param>
/// <param name="ImdbId">IMDb id (from an IMDb URL or <c>tt…</c>).</param>
public sealed partial record ReferenceLink(int? ExternalId, string? ImdbId)
{
    /// <summary>Parses <c>https://www.themoviedb.org/tv/12345-example-show</c>, <c>https://www.imdb.com/title/tt1234567/</c>, <c>tt1234567</c> or <c>12345</c>.</summary>
    /// <param name="text">The pasted text.</param>
    /// <returns>The link, or <see langword="null"/> when it is neither.</returns>
    public static ReferenceLink? TryParse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var value = text.Trim();
        var imdb = ImdbPattern().Match(value);
        if (imdb.Success)
        {
            return new ReferenceLink(null, imdb.Value.ToLowerInvariant());
        }

        var tmdb = TmdbPattern().Match(value);
        if (tmdb.Success)
        {
            return new ReferenceLink(int.Parse(tmdb.Groups["id"].Value, CultureInfo.InvariantCulture), null);
        }

        return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0 ? new ReferenceLink(id, null) : null;
    }

    [GeneratedRegex(@"tt\d{6,10}", RegexOptions.IgnoreCase)]
    private static partial Regex ImdbPattern();

    [GeneratedRegex(@"themoviedb\.org/tv/(?<id>\d{1,9})", RegexOptions.IgnoreCase)]
    private static partial Regex TmdbPattern();
}

/// <summary>A link the user pasted to choose the TMDB film of one of their films.</summary>
/// <param name="ExternalId">TMDB film id (from a TMDB URL or a plain number).</param>
/// <param name="ImdbId">IMDb id (from an IMDb URL or <c>tt…</c>).</param>
public sealed partial record PastedFilmLink(int? ExternalId, string? ImdbId)
{
    /// <summary>Parses <c>https://www.themoviedb.org/movie/12345-example-film</c>, <c>https://www.imdb.com/title/tt1234567/</c>, <c>tt1234567</c> or <c>12345</c>.</summary>
    /// <param name="text">The pasted text.</param>
    /// <returns>The link, or <see langword="null"/> when it is neither.</returns>
    public static PastedFilmLink? TryParse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var value = text.Trim();
        var imdb = ImdbPattern().Match(value);
        if (imdb.Success)
        {
            return new PastedFilmLink(null, imdb.Value.ToLowerInvariant());
        }

        var tmdb = TmdbFilmPattern().Match(value);
        if (tmdb.Success)
        {
            return new PastedFilmLink(int.Parse(tmdb.Groups["id"].Value, CultureInfo.InvariantCulture), null);
        }

        return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0 ? new PastedFilmLink(id, null) : null;
    }

    [GeneratedRegex(@"tt\d{6,10}", RegexOptions.IgnoreCase)]
    private static partial Regex ImdbPattern();

    [GeneratedRegex(@"themoviedb\.org/movie/(?<id>\d{1,9})", RegexOptions.IgnoreCase)]
    private static partial Regex TmdbFilmPattern();
}
