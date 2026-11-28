using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Common;

namespace Kinorascope.Domain.Collection;

/// <summary>A film found by a TMDB search.</summary>
/// <param name="ExternalId">TMDB film id.</param>
/// <param name="Title">Title in the requested language.</param>
/// <param name="OriginalTitle">Original title.</param>
/// <param name="ReleaseDate">Release date, when known.</param>
public sealed record FilmSearchHit(int ExternalId, string Title, string? OriginalTitle, DateOnly? ReleaseDate);

/// <summary>A film's details: the collection it belongs to.</summary>
/// <param name="ExternalId">TMDB film id.</param>
/// <param name="Title">Title.</param>
/// <param name="ReleaseDate">Release date, when known.</param>
/// <param name="CollectionId">TMDB collection id, or <see langword="null"/> for a film of no series.</param>
/// <param name="CollectionName">Collection name.</param>
/// <param name="RuntimeMinutes">TMDB's runtime in minutes (0 = TMDB has none), or <see langword="null"/> when not read.</param>
public sealed record FilmReference(int ExternalId, string Title, DateOnly? ReleaseDate, int? CollectionId, string? CollectionName, int? RuntimeMinutes = null);

/// <summary>One film of a TMDB collection.</summary>
/// <param name="ExternalId">TMDB film id.</param>
/// <param name="Title">Title.</param>
/// <param name="ReleaseDate">Release date, or <see langword="null"/> when not announced.</param>
public sealed record CollectionPart(int ExternalId, string Title, DateOnly? ReleaseDate);

/// <summary>A TMDB collection with its films.</summary>
/// <param name="ExternalId">TMDB collection id.</param>
/// <param name="Name">Name, e.g. <c>Brassfield Collection</c>.</param>
/// <param name="Parts">Its films.</param>
public sealed record CollectionReference(int ExternalId, string Name, IReadOnlyList<CollectionPart> Parts);

/// <summary>Where a film's TMDB match came from (the user &gt; Plex &gt; the app's search).</summary>
public enum FilmMatchSource
{
    /// <summary>The app's TMDB search (or not matched yet).</summary>
    Search = 0,

    /// <summary>The user's media server (Plex) by the film's file paths.</summary>
    MediaServer = 1,

    /// <summary>The user: confirmed, linked, <i>I have it</i>, not on TMDB or <i>Not this film</i>.</summary>
    Owner = 2,
}

/// <summary>A film file as the user's media server knows it (Plex).</summary>
/// <param name="FilePath">The file's absolute path.</param>
/// <param name="TmdbId">TMDB film id, when the server has one.</param>
/// <param name="ImdbId">IMDb id (<c>tt…</c>), when the server has one.</param>
/// <param name="Title">The server's title.</param>
/// <param name="Year">The server's year.</param>
public sealed record MediaServerFilm(string FilePath, int? TmdbId, string? ImdbId, string Title, int? Year);

/// <summary>A film's id from the media server (<see cref="FilmSeriesPolicy.ServerId"/>).</summary>
/// <param name="TmdbId">TMDB film id, or <see langword="null"/> when the server has only the IMDb id.</param>
/// <param name="ImdbId">IMDb id, when known.</param>
public sealed record ServerFilmId(int? TmdbId, string? ImdbId)
{
    /// <summary>Gets the id as it is remembered on the film (<c>tmdb:18329</c> or <c>imdb:tt1099517</c>).</summary>
    public string Key => TmdbId is { } tmdb ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"tmdb:{tmdb}") : $"imdb:{ImdbId}";
}

/// <summary>A TMDB film the user may confirm for one of their films.</summary>
/// <param name="ExternalId">TMDB film id.</param>
/// <param name="Title">Title.</param>
/// <param name="Year">Release year.</param>
/// <param name="Similarity">Title similarity 0–1.</param>
public sealed record FilmCandidate(int ExternalId, string Title, int? Year, double Similarity);

/// <summary>
/// One film of the movie libraries (title and year, whatever library) and its TMDB match: matched or confirmed
/// with its TMDB id and the collection it belongs to, waiting for the user with candidates, not found, or not on TMDB by the user.
/// </summary>
public sealed class TrackedFilm : AggregateRoot<TrackedFilmId>
{
    private List<FilmCandidate> _candidates = [];

    private TrackedFilm(TrackedFilmId id, string filmKey, string title, int? year, DateTime nowUtc)
        : base(id)
    {
        FilmKey = filmKey;
        Title = title;
        Year = year;
        MatchState = ShowMatchState.Unchecked;
        CreatedAtUtc = nowUtc;
        UpdatedAtUtc = nowUtc;
    }

    private TrackedFilm()
    {
        FilmKey = string.Empty;
        Title = string.Empty;
    }

    /// <summary>Gets the film's key (<see cref="FilmSeriesPolicy.Key"/>: title key and year).</summary>
    public string FilmKey { get; private set; }

    /// <summary>Gets the title as the catalogue has it.</summary>
    public string Title { get; private set; }

    /// <summary>Gets the year as the catalogue has it.</summary>
    public int? Year { get; private set; }

    /// <summary>Gets the match state.</summary>
    public ShowMatchState MatchState { get; private set; }

    /// <summary>Gets where the match came from.</summary>
    public FilmMatchSource MatchSource { get; private set; }

    /// <summary>
    /// Gets the media server's id the film was last matched from or tried with (<see cref="ServerFilmId.Key"/>) — the film is checked
    /// again only when the server's id changes (an id TMDB removed is not tried at every check).
    /// </summary>
    public string? MediaServerId { get; private set; }

    /// <summary>Gets the TMDB film id, when matched or confirmed.</summary>
    public int? ExternalId { get; private set; }

    /// <summary>Gets the TMDB title.</summary>
    public string? ExternalTitle { get; private set; }

    /// <summary>Gets the similarity of an automatic match.</summary>
    public double? MatchSimilarity { get; private set; }

    /// <summary>Gets the TMDB collection the film belongs to, when read.</summary>
    public int? CollectionId { get; private set; }

    /// <summary>Gets the collection's name.</summary>
    public string? CollectionName { get; private set; }

    /// <summary>Gets TMDB's runtime in minutes (0 = TMDB has none; <see langword="null"/> = not read yet) — the file health check compares
    /// the film's length with it.</summary>
    public int? RuntimeMinutes { get; private set; }

    /// <summary>Gets when the linked film's details (its collection) were last read — <see langword="null"/> until then.</summary>
    public DateTime? CheckedAtUtc { get; private set; }

    /// <summary>Gets the last error of a check.</summary>
    public string? LastError { get; private set; }

    /// <summary>Gets when the film was first tracked.</summary>
    public DateTime CreatedAtUtc { get; private set; }

    /// <summary>Gets when the film was last changed.</summary>
    public DateTime UpdatedAtUtc { get; private set; }

    /// <summary>Gets the candidates waiting for the user.</summary>
    public IReadOnlyList<FilmCandidate> Candidates => _candidates;

    /// <summary>Gets when the search answer the film holds (the matched title, the candidates) was stored, or <see langword="null"/>.</summary>
    public DateTime? SearchedAtUtc { get; private set; }

    /// <summary>
    /// Gets when the film's TMDB data was removed because it could not be refreshed for six months (<see cref="TmdbDataAgePolicy"/>) —
    /// the film needs a new check; <see langword="null"/> once it was read again or the user decided.
    /// </summary>
    public DateTime? TmdbDataRemovedAtUtc { get; private set; }

    /// <summary>Gets a value indicating whether the film has a TMDB id (matched or confirmed).</summary>
    public bool IsLinked => ExternalId is not null && MatchState is ShowMatchState.Matched or ShowMatchState.Confirmed;

    /// <summary>
    /// Gets a value indicating whether the film holds anything TMDB answered: its TMDB title, the collection's name, the runtime or the
    /// candidates of a search. The TMDB ids (the film's, its collection's) are links, not answers — kept in every case.
    /// </summary>
    public bool HoldsTmdbData => ExternalTitle is not null || CollectionName is not null || RuntimeMinutes is not null || _candidates.Count > 0;

    /// <summary>
    /// Gets when the oldest TMDB answer the film holds was obtained (a read of the linked film's details renews all of it; otherwise the
    /// older of the search and the last details read), or <see langword="null"/> when it holds none. A row from before the time of a
    /// search was stored counts from its creation.
    /// </summary>
    public DateTime? TmdbDataObtainedAtUtc
    {
        get
        {
            if (!HoldsTmdbData)
            {
                return null;
            }

            if (IsLinked)
            {
                return CheckedAtUtc ?? SearchedAtUtc ?? CreatedAtUtc;
            }

            DateTime? search = _candidates.Count > 0 || ExternalTitle is not null ? SearchedAtUtc ?? CreatedAtUtc : null;
            DateTime? details = CollectionName is not null || RuntimeMinutes is not null ? CheckedAtUtc ?? CreatedAtUtc : null;
            return search is { } searched && details is { } read ? (searched < read ? searched : read) : search ?? details;
        }
    }

    /// <summary>
    /// Gets a value indicating whether the user decided the match (confirmed, not on TMDB, or <i>Not this film</i>) — never changed
    /// by the search or the media server.
    /// </summary>
    public bool IsOwnerDecision => MatchSource == FilmMatchSource.Owner || MatchState is ShowMatchState.Confirmed or ShowMatchState.NotListed;

    /// <summary>Starts tracking a film.</summary>
    /// <param name="title">Title from the catalogue.</param>
    /// <param name="year">Year from the catalogue.</param>
    /// <param name="nowUtc">Now (UTC).</param>
    /// <returns>The film.</returns>
    public static TrackedFilm Track(string title, int? year, DateTime nowUtc) =>
        new(TrackedFilmId.New(), FilmSeriesPolicy.Key(title, year), Guard.NotBlank(title, nameof(title)), year, Guard.Utc(nowUtc, nameof(nowUtc)));

    /// <summary>Applies an automatic match (ignored once the user decided).</summary>
    /// <param name="decision">The decision of <see cref="FilmSeriesPolicy.Decide"/>.</param>
    /// <param name="nowUtc">Now (UTC).</param>
    /// <returns><see langword="true"/> when applied.</returns>
    public bool ApplyAutomaticMatch(ShowMatchDecision decision, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(decision);
        if (IsOwnerDecision)
        {
            return false;
        }

        if (decision.Match?.ExternalId != ExternalId)
        {
            ClearDetails();
            CheckedAtUtc = null;
        }

        MatchState = decision.State;
        MatchSource = FilmMatchSource.Search;
        ExternalId = decision.Match?.ExternalId;
        ExternalTitle = decision.Match?.Name;
        MatchSimilarity = decision.Match?.Similarity;
        _candidates = [.. decision.Candidates.Select(candidate => new FilmCandidate(candidate.ExternalId, candidate.Name, candidate.FirstAirYear, candidate.Similarity))];
        SearchedAtUtc = decision.Match is not null || decision.Candidates.Count > 0 ? Guard.Utc(nowUtc, nameof(nowUtc)) : null;
        TmdbDataRemovedAtUtc = null;
        LastError = null;
        Touch(nowUtc);
        return true;
    }

    /// <summary>
    /// Applies the media server's film (Plex): wins over the app's search, never over the user's decision. The same
    /// film only records the source; another film is linked and its details are read at the check.
    /// </summary>
    /// <param name="externalId">TMDB film id from the server.</param>
    /// <param name="title">Its TMDB title, when read.</param>
    /// <param name="serverId">The server's id (<see cref="ServerFilmId.Key"/>).</param>
    /// <param name="nowUtc">Now (UTC).</param>
    /// <returns><see langword="true"/> when applied.</returns>
    public bool ApplyServerMatch(int externalId, string? title, string serverId, DateTime nowUtc)
    {
        if (externalId <= 0)
        {
            throw new DomainException("The TMDB film id must be positive.");
        }

        if (IsOwnerDecision)
        {
            return false;
        }

        if (!IsLinked || ExternalId != externalId)
        {
            ClearDetails();
            CheckedAtUtc = null;
            MatchState = ShowMatchState.Matched;
            ExternalId = externalId;
        }

        if (!string.IsNullOrWhiteSpace(title))
        {
            SearchedAtUtc = Guard.Utc(nowUtc, nameof(nowUtc)); // TMDB's title, read now
        }

        ExternalTitle = string.IsNullOrWhiteSpace(title) ? ExternalTitle ?? externalId.ToString(System.Globalization.CultureInfo.InvariantCulture) : title;
        MatchSource = FilmMatchSource.MediaServer;
        MediaServerId = Guard.NotBlank(serverId, nameof(serverId));
        MatchSimilarity = null;
        _candidates = [];
        LastError = null;
        Touch(nowUtc);
        return true;
    }

    /// <summary>The user confirms a TMDB film (a candidate or a link).</summary>
    /// <param name="externalId">TMDB film id.</param>
    /// <param name="title">Its title.</param>
    /// <param name="nowUtc">Now (UTC).</param>
    public void Confirm(int externalId, string title, DateTime nowUtc)
    {
        if (externalId <= 0)
        {
            throw new DomainException("The TMDB film id must be positive.");
        }

        if (ExternalId != externalId)
        {
            ClearDetails();
        }

        MatchState = ShowMatchState.Confirmed;
        MatchSource = FilmMatchSource.Owner;
        ExternalId = externalId;
        ExternalTitle = Guard.NotBlank(title, nameof(title));
        MatchSimilarity = null;
        _candidates = [];
        CheckedAtUtc = null; // its collection is read at the next check
        SearchedAtUtc = Guard.Utc(nowUtc, nameof(nowUtc)); // the title the user chose is TMDB's, read now
        TmdbDataRemovedAtUtc = null;
        Touch(nowUtc);
    }

    /// <summary>The user says the film is not on TMDB (or not a film).</summary>
    /// <param name="nowUtc">Now (UTC).</param>
    public void MarkNotListed(DateTime nowUtc)
    {
        MatchState = ShowMatchState.NotListed;
        MatchSource = FilmMatchSource.Owner;
        ExternalId = null;
        ExternalTitle = null;
        MatchSimilarity = null;
        _candidates = [];
        SearchedAtUtc = null;
        TmdbDataRemovedAtUtc = null;
        ClearDetails();
        CheckedAtUtc = null;
        Touch(nowUtc);
    }

    /// <summary>Forgets the match: the next check searches again.</summary>
    /// <param name="nowUtc">Now (UTC).</param>
    public void ResetMatch(DateTime nowUtc)
    {
        MatchState = ShowMatchState.Unchecked;
        MatchSource = FilmMatchSource.Search;
        ExternalId = null;
        ExternalTitle = null;
        MatchSimilarity = null;
        _candidates = [];
        SearchedAtUtc = null;
        TmdbDataRemovedAtUtc = null;
        ClearDetails();
        CheckedAtUtc = null;
        Touch(nowUtc);
    }

    /// <summary>Remembers a media server's id that gave no TMDB film (removed from TMDB, or an IMDb id TMDB does not know).</summary>
    /// <param name="serverId">The server's id (<see cref="ServerFilmId.Key"/>).</param>
    /// <param name="nowUtc">Now (UTC).</param>
    public void NoteServerIdTried(string serverId, DateTime nowUtc)
    {
        MediaServerId = Guard.NotBlank(serverId, nameof(serverId));
        Touch(nowUtc);
    }

    /// <summary>
    /// The user says the matched film is not theirs (<i>Not this film</i>): the match is removed and the film waits in
    /// <i>Films to confirm</i>; neither the search nor the media server matches it again until <see cref="ResetMatch"/>.
    /// </summary>
    /// <param name="nowUtc">Now (UTC).</param>
    public void Reject(DateTime nowUtc)
    {
        MatchState = ShowMatchState.NeedsConfirmation;
        MatchSource = FilmMatchSource.Owner;
        ExternalId = null;
        ExternalTitle = null;
        MatchSimilarity = null;
        _candidates = [];
        SearchedAtUtc = null;
        TmdbDataRemovedAtUtc = null;
        ClearDetails();
        CheckedAtUtc = null;
        LastError = null;
        Touch(nowUtc);
    }

    /// <summary>Applies the linked film's details: its collection.</summary>
    /// <param name="reference">The details.</param>
    /// <param name="nowUtc">Now (UTC).</param>
    public void ApplyDetails(FilmReference reference, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(reference);
        if (!IsLinked || reference.ExternalId != ExternalId)
        {
            throw new DomainException("Film details can only be applied to the linked film.");
        }

        ExternalTitle = reference.Title;
        CollectionId = reference.CollectionId;
        CollectionName = reference.CollectionName;
        RuntimeMinutes = reference.RuntimeMinutes ?? 0;
        CheckedAtUtc = Guard.Utc(nowUtc, nameof(nowUtc));
        LastError = null;
        TmdbDataRemovedAtUtc = null;
        Touch(nowUtc);
    }

    /// <summary>Records a failed check (the next check tries again).</summary>
    /// <param name="error">The error.</param>
    /// <param name="nowUtc">Now (UTC).</param>
    public void RecordCheckFailure(string error, DateTime nowUtc)
    {
        LastError = string.IsNullOrWhiteSpace(error) ? "Unknown error" : error.Trim();
        Touch(nowUtc);
    }

    /// <summary>
    /// Removes the film's TMDB data because it could not be refreshed for six months (TMDB's terms — <see cref="TmdbDataAgePolicy"/>):
    /// the TMDB title, the collection's name, the runtime and the candidates of a search. Kept: the TMDB ids (the film's and its
    /// collection's), the match and its source, Plex's id, the user's decisions and the error of the last check. A film that waited for
    /// the user's confirmation after a search counts as not checked again (its candidates are gone); a film the user rejected
    /// (<i>Not this film</i>) keeps waiting for the user. The film then needs a new check (<see cref="TmdbDataRemovedAtUtc"/>). Idempotent.
    /// </summary>
    /// <param name="nowUtc">Now (UTC).</param>
    /// <returns><see langword="true"/> when anything was removed.</returns>
    public bool RemoveTmdbData(DateTime nowUtc)
    {
        if (!HoldsTmdbData)
        {
            return false;
        }

        ExternalTitle = null;
        CollectionName = null;
        RuntimeMinutes = null;
        _candidates = [];
        SearchedAtUtc = null;
        CheckedAtUtc = null;
        if (MatchState == ShowMatchState.NeedsConfirmation && MatchSource != FilmMatchSource.Owner)
        {
            MatchState = ShowMatchState.Unchecked;
        }

        TmdbDataRemovedAtUtc = Guard.Utc(nowUtc, nameof(nowUtc));
        Touch(nowUtc);
        return true;
    }

    /// <summary>The details belong to the linked TMDB film: they go when the link goes or changes.</summary>
    private void ClearDetails()
    {
        CollectionId = null;
        CollectionName = null;
        RuntimeMinutes = null;
    }

    private void Touch(DateTime nowUtc) => UpdatedAtUtc = Guard.Utc(nowUtc, nameof(nowUtc));
}

/// <summary>
/// A TMDB collection one of the user's films belongs to: its films as TMDB lists them, when they were read,
/// and the user's ignores — the whole series, or single films of it.
/// </summary>
public sealed class FilmCollection : AggregateRoot<FilmCollectionId>
{
    private List<CollectionPart> _parts = [];
    private List<int> _ignoredParts = [];

    private FilmCollection(FilmCollectionId id, CollectionReference reference, DateTime nowUtc)
        : base(id)
    {
        ExternalId = reference.ExternalId;
        Name = reference.Name;
        _parts = [.. reference.Parts];
        ReadAtUtc = nowUtc;
    }

    private FilmCollection()
    {
        Name = string.Empty;
    }

    /// <summary>Gets the TMDB collection id.</summary>
    public int ExternalId { get; private set; }

    /// <summary>Gets the name.</summary>
    public string Name { get; private set; }

    /// <summary>Gets the films, in release order.</summary>
    public IReadOnlyList<CollectionPart> Parts => _parts;

    /// <summary>Gets when the films were last read.</summary>
    public DateTime ReadAtUtc { get; private set; }

    /// <summary>Gets a value indicating whether the user ignores the whole series.</summary>
    public bool IsIgnored { get; private set; }

    /// <summary>Gets the films of the series the user ignores (TMDB ids).</summary>
    public IReadOnlyList<int> IgnoredParts => _ignoredParts;

    /// <summary>
    /// Gets when the series' TMDB data was removed because it could not be refreshed for six months (<see cref="TmdbDataAgePolicy"/>) —
    /// it needs a new check; <see langword="null"/> once it was read again.
    /// </summary>
    public DateTime? TmdbDataRemovedAtUtc { get; private set; }

    /// <summary>Gets a value indicating whether the series holds anything TMDB answered (its name, its films).</summary>
    public bool HoldsTmdbData => Name.Length > 0 || _parts.Count > 0;

    /// <summary>Gets when the series' TMDB data was obtained, or <see langword="null"/> when it holds none.</summary>
    public DateTime? TmdbDataObtainedAtUtc => HoldsTmdbData ? ReadAtUtc : null;

    /// <summary>Keeps a collection as TMDB lists it.</summary>
    /// <param name="reference">The collection.</param>
    /// <param name="nowUtc">Now (UTC).</param>
    /// <returns>The collection.</returns>
    public static FilmCollection Read(CollectionReference reference, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(reference);
        var collection = new FilmCollection(FilmCollectionId.New(), reference, Guard.Utc(nowUtc, nameof(nowUtc)));
        collection.Apply(reference, nowUtc);
        return collection;
    }

    /// <summary>Reads the collection again.</summary>
    /// <param name="reference">The collection as TMDB lists it now.</param>
    /// <param name="nowUtc">Now (UTC).</param>
    public void Apply(CollectionReference reference, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(reference);
        if (reference.ExternalId != ExternalId)
        {
            throw new DomainException("Another collection's films cannot be applied.");
        }

        Name = Guard.NotBlank(reference.Name, nameof(reference.Name));
        _parts = [.. reference.Parts.OrderBy(part => part.ReleaseDate ?? DateOnly.MaxValue).ThenBy(part => part.Title, StringComparer.Ordinal)];
        ReadAtUtc = Guard.Utc(nowUtc, nameof(nowUtc));
        TmdbDataRemovedAtUtc = null;
    }

    /// <summary>
    /// Removes the series' TMDB data because it could not be refreshed for six months (TMDB's terms — <see cref="TmdbDataAgePolicy"/>):
    /// its name and its films. Kept: the TMDB collection id and the user's ignores (the series, single films). It is read again at the
    /// next check. Idempotent.
    /// </summary>
    /// <param name="nowUtc">Now (UTC).</param>
    /// <returns><see langword="true"/> when anything was removed.</returns>
    public bool RemoveTmdbData(DateTime nowUtc)
    {
        if (!HoldsTmdbData)
        {
            return false;
        }

        Name = string.Empty;
        _parts = [];
        TmdbDataRemovedAtUtc = Guard.Utc(nowUtc, nameof(nowUtc));
        return true;
    }

    /// <summary>The user ignores the whole series, or shows it again.</summary>
    /// <param name="ignored">Whether to ignore.</param>
    public void SetIgnored(bool ignored) => IsIgnored = ignored;

    /// <summary>The user ignores one film of the series, or shows it again.</summary>
    /// <param name="externalId">TMDB film id.</param>
    /// <param name="ignored">Whether to ignore.</param>
    public void SetPartIgnored(int externalId, bool ignored)
    {
        _ignoredParts.Remove(externalId);
        if (ignored)
        {
            _ignoredParts.Add(externalId);
        }
    }
}
