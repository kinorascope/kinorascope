using System.Globalization;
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

/// <summary>One film of a stored film series (a part), with its id at the series' service as text.</summary>
/// <param name="Id">The film's id at the service.</param>
/// <param name="Title">Title.</param>
/// <param name="ReleaseDate">Release date, or <see langword="null"/> when not announced.</param>
public sealed record SeriesPart(string Id, string Title, DateOnly? ReleaseDate);

/// <summary>
/// One film of the movie libraries (title and year, whatever library): its links to the online services — one
/// <see cref="FilmLink"/> per service with that service's match and details, and the media server's key of the film (a link to
/// <see cref="ServiceId.Plex"/>).
/// </summary>
public sealed class TrackedFilm : AggregateRoot<TrackedFilmId>
{
    private List<FilmLink> _links = [];

    private TrackedFilm(TrackedFilmId id, string filmKey, string title, int? year, DateTime nowUtc)
        : base(id)
    {
        FilmKey = filmKey;
        Title = title;
        Year = year;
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

    /// <summary>Gets the film's links to the services (one per service).</summary>
    public IReadOnlyList<FilmLink> Links => _links;

    /// <summary>Gets when the film was first tracked.</summary>
    public DateTime CreatedAtUtc { get; private set; }

    /// <summary>Gets when the film was last changed.</summary>
    public DateTime UpdatedAtUtc { get; private set; }

    /// <summary>
    /// Gets the media server's key the film was last matched from or tried with (<see cref="ServerFilmId.Key"/>) — the film is checked
    /// again only when the server's key changes.
    /// </summary>
    public string? ServerKey => LinkAt(ServiceId.Plex)?.ExternalId;

    /// <summary>Starts tracking a film.</summary>
    /// <param name="title">Title from the catalogue.</param>
    /// <param name="year">Year from the catalogue.</param>
    /// <param name="nowUtc">Now (UTC).</param>
    /// <returns>The film.</returns>
    public static TrackedFilm Track(string title, int? year, DateTime nowUtc) =>
        new(TrackedFilmId.New(), FilmSeriesPolicy.Key(title, year), Guard.NotBlank(title, nameof(title)), year, Guard.Utc(nowUtc, nameof(nowUtc)));

    /// <summary>Returns the film's link to a service, or <see langword="null"/> when it has none yet.</summary>
    /// <param name="service">The service.</param>
    /// <returns>The link.</returns>
    public FilmLink? LinkAt(ServiceId service) => _links.FirstOrDefault(link => link.Service == service);

    /// <summary>Applies an automatic match at a service (ignored once the user decided it).</summary>
    /// <param name="service">The service.</param>
    /// <param name="decision">The decision of <see cref="FilmSeriesPolicy.Decide"/>.</param>
    /// <param name="nowUtc">Now (UTC).</param>
    /// <returns><see langword="true"/> when applied.</returns>
    public bool ApplyAutomaticMatch(ServiceId service, ShowMatchDecision decision, DateTime nowUtc) =>
        Changed(Link(service, nowUtc).ApplyAutomaticMatch(decision, nowUtc), nowUtc);

    /// <summary>
    /// Applies the media server's film (Plex): wins over the app's search, never over the user's decision. The same entry only records the
    /// source; another entry is linked and its details are read at the check. The server's key is kept on the media-server link.
    /// </summary>
    /// <param name="service">The service the server's id belongs to (TMDB).</param>
    /// <param name="externalId">The entry's id from the server.</param>
    /// <param name="title">Its title at the service, when read.</param>
    /// <param name="serverKey">The server's key (<see cref="ServerFilmId.Key"/>).</param>
    /// <param name="nowUtc">Now (UTC).</param>
    /// <returns><see langword="true"/> when applied.</returns>
    public bool ApplyServerMatch(ServiceId service, int externalId, string? title, string serverKey, DateTime nowUtc)
    {
        if (externalId <= 0)
        {
            throw new DomainException("The film id must be positive.");
        }

        if (LinkAt(service)?.IsOwnerDecision == true)
        {
            return false;
        }

        Link(service, nowUtc).ApplyServerMatch(externalId, title, nowUtc);
        Link(ServiceId.Plex, nowUtc).RecordServerKey(serverKey, nowUtc);
        return Changed(true, nowUtc);
    }

    /// <summary>Remembers a media server's key that gave no film (removed from the service, or an IMDb id the service does not know).</summary>
    /// <param name="serverKey">The server's key (<see cref="ServerFilmId.Key"/>).</param>
    /// <param name="nowUtc">Now (UTC).</param>
    public void NoteServerIdTried(string serverKey, DateTime nowUtc)
    {
        Link(ServiceId.Plex, nowUtc).RecordServerKey(serverKey, nowUtc);
        Touch(nowUtc);
    }

    /// <summary>The user confirms an entry of a service (a candidate or a link).</summary>
    /// <param name="service">The service.</param>
    /// <param name="externalId">The entry's id.</param>
    /// <param name="title">Its title.</param>
    /// <param name="nowUtc">Now (UTC).</param>
    public void Confirm(ServiceId service, int externalId, string title, DateTime nowUtc)
    {
        Link(service, nowUtc).Confirm(externalId, title, nowUtc);
        Touch(nowUtc);
    }

    /// <summary>The user says the film is not at a service (or not a film).</summary>
    /// <param name="service">The service.</param>
    /// <param name="nowUtc">Now (UTC).</param>
    public void MarkNotListed(ServiceId service, DateTime nowUtc)
    {
        Link(service, nowUtc).MarkNotListed(nowUtc);
        Touch(nowUtc);
    }

    /// <summary>Forgets the match at a service: the next check searches again.</summary>
    /// <param name="service">The service.</param>
    /// <param name="nowUtc">Now (UTC).</param>
    public void ResetMatch(ServiceId service, DateTime nowUtc)
    {
        Link(service, nowUtc).ResetMatch(nowUtc);
        Touch(nowUtc);
    }

    /// <summary>The user says the film matched at a service is not theirs (<i>Not this film</i>).</summary>
    /// <param name="service">The service.</param>
    /// <param name="nowUtc">Now (UTC).</param>
    public void Reject(ServiceId service, DateTime nowUtc)
    {
        Link(service, nowUtc).Reject(nowUtc);
        Touch(nowUtc);
    }

    /// <summary>Applies the linked film's details at a service: its series and running time.</summary>
    /// <param name="service">The service.</param>
    /// <param name="reference">The details.</param>
    /// <param name="nowUtc">Now (UTC).</param>
    public void ApplyDetails(ServiceId service, FilmReference reference, DateTime nowUtc)
    {
        (LinkAt(service) ?? throw new DomainException("Film details can only be applied to the linked film.")).ApplyDetails(reference, nowUtc);
        Touch(nowUtc);
    }

    /// <summary>Links the film at a service to the entry its ids found there, with that entry's running time (Wikidata).</summary>
    /// <param name="service">The service.</param>
    /// <param name="externalId">The entry's id.</param>
    /// <param name="runtimeMinutes">The running time, when the service has one.</param>
    /// <param name="nowUtc">Now (UTC).</param>
    /// <returns><see langword="true"/> when applied.</returns>
    public bool ApplyCrosswalk(ServiceId service, string externalId, int? runtimeMinutes, DateTime nowUtc) =>
        Changed(Link(service, nowUtc).ApplyCrosswalk(externalId, runtimeMinutes, nowUtc), nowUtc);

    /// <summary>Records that a service has no entry for the film's ids.</summary>
    /// <param name="service">The service.</param>
    /// <param name="nowUtc">Now (UTC).</param>
    public void RecordCrosswalkMiss(ServiceId service, DateTime nowUtc)
    {
        Link(service, nowUtc).RecordCrosswalkMiss(nowUtc);
        Touch(nowUtc);
    }

    /// <summary>Records a failed check at a service (the next check tries again).</summary>
    /// <param name="service">The service.</param>
    /// <param name="error">The error.</param>
    /// <param name="nowUtc">Now (UTC).</param>
    public void RecordCheckFailure(ServiceId service, string error, DateTime nowUtc)
    {
        Link(service, nowUtc).RecordCheckFailure(error, nowUtc);
        Touch(nowUtc);
    }

    /// <summary>Removes a service's data held for the film for its age (<see cref="FilmLink.RemoveData"/>). Idempotent.</summary>
    /// <param name="service">The service.</param>
    /// <param name="nowUtc">Now (UTC).</param>
    /// <returns><see langword="true"/> when anything was removed.</returns>
    public bool RemoveServiceData(ServiceId service, DateTime nowUtc) =>
        LinkAt(service) is { } link && Changed(link.RemoveData(nowUtc), nowUtc);

    private FilmLink Link(ServiceId service, DateTime nowUtc)
    {
        if (LinkAt(service) is { } link)
        {
            return link;
        }

        var created = FilmLink.Create(service, nowUtc);
        _links.Add(created);
        return created;
    }

    private bool Changed(bool changed, DateTime nowUtc)
    {
        if (changed)
        {
            Touch(nowUtc);
        }

        return changed;
    }

    private void Touch(DateTime nowUtc) => UpdatedAtUtc = Guard.Utc(nowUtc, nameof(nowUtc));
}

/// <summary>
/// A film series of one service one of the user's films belongs to (a TMDB collection): its films as the service lists them, when they
/// were read, and the user's ignores — the whole series, or single films of it.
/// </summary>
public sealed class FilmCollection : AggregateRoot<FilmCollectionId>
{
    private List<SeriesPart> _parts = [];
    private List<string> _ignoredParts = [];

    private FilmCollection(FilmCollectionId id, ServiceId service, CollectionReference reference, DateTime nowUtc)
        : base(id)
    {
        Service = service;
        ExternalId = reference.ExternalId.ToString(CultureInfo.InvariantCulture);
        Name = reference.Name;
        ReadAtUtc = nowUtc;
    }

    private FilmCollection()
    {
        ExternalId = string.Empty;
        Name = string.Empty;
    }

    /// <summary>Gets the service the series belongs to.</summary>
    public ServiceId Service { get; private set; }

    /// <summary>Gets the series' id at its service (as text).</summary>
    public string ExternalId { get; private set; }

    /// <summary>Gets the name.</summary>
    public string Name { get; private set; }

    /// <summary>Gets the films, in release order.</summary>
    public IReadOnlyList<SeriesPart> Parts => _parts;

    /// <summary>Gets when the films were last read.</summary>
    public DateTime ReadAtUtc { get; private set; }

    /// <summary>Gets a value indicating whether the user ignores the whole series.</summary>
    public bool IsIgnored { get; private set; }

    /// <summary>Gets the films of the series the user ignores (their ids at the series' service).</summary>
    public IReadOnlyList<string> IgnoredParts => _ignoredParts;

    /// <summary>
    /// Gets when the series' data was removed for its age (TMDB's six months — <see cref="TmdbDataAgePolicy"/>) — it needs a new check;
    /// <see langword="null"/> once it was read again.
    /// </summary>
    public DateTime? DataRemovedAtUtc { get; private set; }

    /// <summary>Gets a value indicating whether the series holds anything its service answered (its name, its films).</summary>
    public bool HoldsData => Name.Length > 0 || _parts.Count > 0;

    /// <summary>Gets when the series' data was obtained, or <see langword="null"/> when it holds none.</summary>
    public DateTime? DataObtainedAtUtc => HoldsData ? ReadAtUtc : null;

    /// <summary>Keeps a series as its service lists it.</summary>
    /// <param name="service">The service.</param>
    /// <param name="reference">The series.</param>
    /// <param name="nowUtc">Now (UTC).</param>
    /// <returns>The series.</returns>
    public static FilmCollection Read(ServiceId service, CollectionReference reference, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(reference);
        var collection = new FilmCollection(FilmCollectionId.New(), service, reference, Guard.Utc(nowUtc, nameof(nowUtc)));
        collection.Apply(reference, nowUtc);
        return collection;
    }

    /// <summary>Reads the series again.</summary>
    /// <param name="reference">The series as its service lists it now.</param>
    /// <param name="nowUtc">Now (UTC).</param>
    public void Apply(CollectionReference reference, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(reference);
        if (reference.ExternalId.ToString(CultureInfo.InvariantCulture) != ExternalId)
        {
            throw new DomainException("Another collection's films cannot be applied.");
        }

        Name = Guard.NotBlank(reference.Name, nameof(reference.Name));
        _parts = [.. reference.Parts
            .OrderBy(part => part.ReleaseDate ?? DateOnly.MaxValue).ThenBy(part => part.Title, StringComparer.Ordinal)
            .Select(part => new SeriesPart(part.ExternalId.ToString(CultureInfo.InvariantCulture), part.Title, part.ReleaseDate))];
        ReadAtUtc = Guard.Utc(nowUtc, nameof(nowUtc));
        DataRemovedAtUtc = null;
    }

    /// <summary>
    /// Removes the series' data for its age (TMDB's terms — <see cref="TmdbDataAgePolicy"/>): its name and its films. Kept: the series' id
    /// and the user's ignores (the series, single films). It is read again at the next check. Idempotent.
    /// </summary>
    /// <param name="nowUtc">Now (UTC).</param>
    /// <returns><see langword="true"/> when anything was removed.</returns>
    public bool RemoveData(DateTime nowUtc)
    {
        if (!HoldsData)
        {
            return false;
        }

        Name = string.Empty;
        _parts = [];
        DataRemovedAtUtc = Guard.Utc(nowUtc, nameof(nowUtc));
        return true;
    }

    /// <summary>The user ignores the whole series, or shows it again.</summary>
    /// <param name="ignored">Whether to ignore.</param>
    public void SetIgnored(bool ignored) => IsIgnored = ignored;

    /// <summary>The user ignores one film of the series, or shows it again.</summary>
    /// <param name="partId">The film's id at the series' service.</param>
    /// <param name="ignored">Whether to ignore.</param>
    public void SetPartIgnored(string partId, bool ignored)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(partId);
        _ignoredParts.Remove(partId);
        if (ignored)
        {
            _ignoredParts.Add(partId);
        }
    }
}
