using System.Globalization;
using Kinorascope.Domain.Common;

namespace Kinorascope.Domain.Collection;

/// <summary>Where a link came from (the user &gt; the media server &gt; a crosswalk &gt; the app's search).</summary>
public enum LinkSource
{
    /// <summary>The app's search (or not matched yet).</summary>
    Search = 0,

    /// <summary>The user's media server (Plex) by the film's file paths.</summary>
    MediaServer = 1,

    /// <summary>The user: confirmed, linked, <i>I have it</i>, not listed or <i>Not this film</i>.</summary>
    Owner = 2,

    /// <summary>Found through an id of another service (an IMDb or TMDB id looked up at this service).</summary>
    Crosswalk = 3,
}

/// <summary>An entry of a service the user may confirm for one of their films or shows.</summary>
/// <param name="Id">The entry's id at the service (as text).</param>
/// <param name="Name">Its title or name.</param>
/// <param name="Year">Its year (release, or first air), when known.</param>
/// <param name="Similarity">Title similarity 0–1.</param>
public sealed record LinkCandidate(string Id, string Name, int? Year, double Similarity);

/// <summary>What a service answered about a show: its status, dates and episodes (regular seasons).</summary>
/// <param name="ImdbId">The IMDb id the service gives, when it has one.</param>
/// <param name="Status">Production status.</param>
/// <param name="FirstAirDate">First air date.</param>
/// <param name="LastAirDate">Last air date.</param>
/// <param name="Next">The next announced episode.</param>
/// <param name="Episodes">The episodes of the regular seasons, in order.</param>
public sealed record ShowFacts(
    string? ImdbId,
    ShowStatus Status,
    DateOnly? FirstAirDate,
    DateOnly? LastAirDate,
    NextEpisodeInfo? Next,
    IReadOnlyList<ReferenceEpisode> Episodes);

/// <summary>What a service answered about a film's details: the film series it belongs to and its running time.</summary>
/// <param name="SeriesId">The film series' id at the service (as text), or <see langword="null"/> for a film of no series.</param>
/// <param name="SeriesName">The film series' name.</param>
/// <param name="RuntimeMinutes">The running time in minutes (0 = the service has none), or <see langword="null"/> when not read.</param>
public sealed record FilmFacts(string? SeriesId, string? SeriesName, int? RuntimeMinutes);

/// <summary>
/// A subject's relation to one service: the match (automatic, confirmed, waiting with candidates, not found, not listed), the
/// entry's id and name at the service, when the search and the details were read, the last error and when the service's data was removed
/// for its age. The service's facts live in the derived link. A decision of the user is never changed by an automatic search.
/// </summary>
public abstract class ServiceLink
{
    // private protected (not private): EF maps the field of the derived links and finds only inherited non-private fields.
    private protected List<LinkCandidate> _candidates = [];

    /// <summary>Initializes a new instance of the <see cref="ServiceLink"/> class.</summary>
    /// <param name="service">The service.</param>
    /// <param name="nowUtc">Now (UTC).</param>
    protected ServiceLink(ServiceId service, DateTime nowUtc)
    {
        Service = service;
        State = ShowMatchState.Unchecked;
        Source = LinkSource.Search;
        CreatedAtUtc = Guard.Utc(nowUtc, nameof(nowUtc));
        UpdatedAtUtc = CreatedAtUtc;
    }

    /// <summary>Initializes a new instance of the <see cref="ServiceLink"/> class (persistence only).</summary>
    protected ServiceLink()
    {
    }

    /// <summary>Gets the service.</summary>
    public ServiceId Service { get; private set; }

    /// <summary>Gets the match state.</summary>
    public ShowMatchState State { get; private set; }

    /// <summary>Gets where the link came from.</summary>
    public LinkSource Source { get; private set; }

    /// <summary>Gets the entry's id at the service, when linked (as text).</summary>
    public string? ExternalId { get; private set; }

    /// <summary>Gets the entry's title or name at the service.</summary>
    public string? Name { get; private set; }

    /// <summary>Gets the title similarity of an automatic match (0–1).</summary>
    public double? Similarity { get; private set; }

    /// <summary>Gets the candidates waiting for the user.</summary>
    public IReadOnlyList<LinkCandidate> Candidates => _candidates;

    /// <summary>Gets when the search answer the link holds (the matched name, the candidates) was stored, or <see langword="null"/>.</summary>
    public DateTime? SearchedAtUtc { get; private set; }

    /// <summary>Gets when the linked entry's details were last read, or <see langword="null"/>.</summary>
    public DateTime? CheckedAtUtc { get; private set; }

    /// <summary>Gets the error of the last failed check.</summary>
    public string? LastError { get; private set; }

    /// <summary>
    /// Gets when the service's data was removed for its age (TMDB's six months — <see cref="TmdbDataAgePolicy"/>) — the subject needs a
    /// new check; <see langword="null"/> once it was read again or the user decided.
    /// </summary>
    public DateTime? DataRemovedAtUtc { get; private set; }

    /// <summary>Gets when the link was created.</summary>
    public DateTime CreatedAtUtc { get; private set; }

    /// <summary>Gets when the link was last changed.</summary>
    public DateTime UpdatedAtUtc { get; private set; }

    /// <summary>Gets a value indicating whether the subject is linked to an entry (matched or confirmed).</summary>
    public bool IsLinked => ExternalId is not null && State is ShowMatchState.Matched or ShowMatchState.Confirmed;

    /// <summary>Gets a value indicating whether the user decided the match — never changed by a search or a media server.</summary>
    public bool IsOwnerDecision => Source == LinkSource.Owner || State is ShowMatchState.Confirmed or ShowMatchState.NotListed;

    /// <summary>Gets a value indicating whether the link holds anything the service answered (the id is the link, not an answer).</summary>
    public abstract bool HoldsData { get; }

    /// <summary>Gets when the oldest answer of the service the link holds was obtained, or <see langword="null"/> when it holds none.</summary>
    public abstract DateTime? DataObtainedAtUtc { get; }

    /// <summary>Returns the entry's id as a number (TMDB, TVmaze), or <see langword="null"/>.</summary>
    /// <returns>The number.</returns>
    public int? NumericId() => int.TryParse(ExternalId, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : null;

    /// <summary>Records a failed check (the data held stays; the next check tries again).</summary>
    /// <param name="error">The error.</param>
    /// <param name="nowUtc">Now (UTC).</param>
    public void RecordCheckFailure(string error, DateTime nowUtc)
    {
        LastError = string.IsNullOrWhiteSpace(error) ? "Unknown error" : error.Trim();
        Touch(nowUtc);
    }

    /// <summary>Formats a service's numeric id as stored.</summary>
    /// <param name="id">The id.</param>
    /// <returns>The text.</returns>
    protected static string Text(int id) => id.ToString(CultureInfo.InvariantCulture);

    /// <summary>Sets the match.</summary>
    /// <param name="state">State.</param>
    /// <param name="source">Source.</param>
    /// <param name="externalId">Id at the service.</param>
    /// <param name="name">Name at the service.</param>
    /// <param name="similarity">Similarity.</param>
    /// <param name="candidates">Candidates.</param>
    protected void SetMatch(ShowMatchState state, LinkSource source, string? externalId, string? name, double? similarity, IEnumerable<LinkCandidate> candidates)
    {
        State = state;
        Source = source;
        ExternalId = externalId;
        Name = name;
        Similarity = similarity;
        _candidates = [.. candidates];
    }

    /// <summary>Sets the state alone.</summary>
    /// <param name="state">State.</param>
    protected void SetState(ShowMatchState state) => State = state;

    /// <summary>Sets the source alone.</summary>
    /// <param name="source">Source.</param>
    protected void SetSource(LinkSource source) => Source = source;

    /// <summary>Sets the id alone.</summary>
    /// <param name="externalId">Id.</param>
    protected void SetExternalId(string? externalId) => ExternalId = externalId;

    /// <summary>Sets the name alone.</summary>
    /// <param name="name">Name.</param>
    protected void SetName(string? name) => Name = name;

    /// <summary>Drops the similarity and the candidates.</summary>
    protected void ClearCandidates()
    {
        Similarity = null;
        _candidates = [];
    }

    /// <summary>Sets when the search answer was stored.</summary>
    /// <param name="atUtc">The time, or <see langword="null"/>.</param>
    protected void SetSearchedAt(DateTime? atUtc) => SearchedAtUtc = atUtc is { } at ? Guard.Utc(at, nameof(atUtc)) : null;

    /// <summary>Sets when the details were read.</summary>
    /// <param name="atUtc">The time, or <see langword="null"/>.</param>
    protected void SetCheckedAt(DateTime? atUtc) => CheckedAtUtc = atUtc is { } at ? Guard.Utc(at, nameof(atUtc)) : null;

    /// <summary>Sets the last error.</summary>
    /// <param name="error">The error, or <see langword="null"/>.</param>
    protected void SetError(string? error) => LastError = error;

    /// <summary>Sets when the service's data was removed for its age.</summary>
    /// <param name="atUtc">The time, or <see langword="null"/>.</param>
    protected void SetDataRemovedAt(DateTime? atUtc) => DataRemovedAtUtc = atUtc is { } at ? Guard.Utc(at, nameof(atUtc)) : null;

    /// <summary>Marks a change.</summary>
    /// <param name="nowUtc">Now (UTC).</param>
    protected void Touch(DateTime nowUtc) => UpdatedAtUtc = Guard.Utc(nowUtc, nameof(nowUtc));
}

/// <summary>A show's link to one service, with what the service answered about the show (<see cref="ShowFacts"/>).</summary>
public sealed class ShowLink : ServiceLink
{
    private ShowLink(ServiceId service, DateTime nowUtc)
        : base(service, nowUtc)
    {
    }

    private ShowLink()
    {
    }

    /// <summary>Gets the show's facts at the service (status, dates, episodes), once read.</summary>
    public ShowFacts? Facts { get; private set; }

    /// <summary>Gets the cached episodes of the regular seasons (empty until read).</summary>
    public IReadOnlyList<ReferenceEpisode> Episodes => Facts?.Episodes ?? [];

    /// <summary>Gets the production status (unknown until read).</summary>
    public ShowStatus Status => Facts?.Status ?? ShowStatus.Unknown;

    /// <inheritdoc />
    public override bool HoldsData => Name is not null || Facts is not null || Candidates.Count > 0 || CheckedAtUtc is not null;

    /// <inheritdoc />
    public override DateTime? DataObtainedAtUtc =>
        !HoldsData ? null
        : IsLinked && CheckedAtUtc is { } checkedAt ? checkedAt
        : SearchedAtUtc ?? CheckedAtUtc ?? CreatedAtUtc;

    /// <summary>Creates an unchecked link.</summary>
    /// <param name="service">The service.</param>
    /// <param name="nowUtc">Now (UTC).</param>
    /// <returns>The link.</returns>
    public static ShowLink Create(ServiceId service, DateTime nowUtc) => new(service, nowUtc);

    /// <summary>Applies the result of an automatic search — ignored when the user has decided the match.</summary>
    /// <param name="decision">The match decision.</param>
    /// <param name="nowUtc">Now (UTC).</param>
    /// <returns><see langword="true"/> when the match was applied.</returns>
    public bool ApplyAutomaticMatch(ShowMatchDecision decision, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(decision);
        if (IsOwnerDecision)
        {
            return false;
        }

        var externalId = decision.Match is { } match ? Text(match.ExternalId) : null;
        var changedShow = externalId != ExternalId;
        SetMatch(decision.State, LinkSource.Search, externalId, decision.Match?.Name, decision.Match?.Similarity,
            decision.Candidates.Select(candidate => new LinkCandidate(Text(candidate.ExternalId), candidate.Name, candidate.FirstAirYear, candidate.Similarity)));
        SetSearchedAt(decision.Match is not null || decision.Candidates.Count > 0 ? nowUtc : null);
        SetDataRemovedAt(null);
        if (changedShow)
        {
            ClearReference();
        }

        Touch(nowUtc);
        return true;
    }

    /// <summary>
    /// Links the show to the entry another id found — the show's IMDb id looked up at the service (an id of one service finds the others);
    /// ignored when the user has decided the match.
    /// </summary>
    /// <param name="externalId">The entry's id.</param>
    /// <param name="name">Its name.</param>
    /// <param name="nowUtc">Now (UTC).</param>
    /// <returns><see langword="true"/> when applied.</returns>
    public bool ApplyCrosswalk(int externalId, string name, DateTime nowUtc)
    {
        if (IsOwnerDecision || externalId <= 0)
        {
            return false;
        }

        var id = Text(externalId);
        var changedShow = id != ExternalId;
        SetMatch(ShowMatchState.Matched, LinkSource.Crosswalk, id, Guard.NotBlank(name, nameof(name)), 1.0, []);
        SetSearchedAt(nowUtc);
        SetDataRemovedAt(null);
        if (changedShow)
        {
            ClearReference();
        }

        Touch(nowUtc);
        return true;
    }

    /// <summary>The user links the show to an entry of the service.</summary>
    /// <param name="externalId">The entry's id.</param>
    /// <param name="name">Its name.</param>
    /// <param name="nowUtc">Now (UTC).</param>
    public void Confirm(int externalId, string name, DateTime nowUtc)
    {
        if (externalId <= 0)
        {
            throw new DomainException("The reference id must be positive.");
        }

        if (ExternalId != Text(externalId))
        {
            ClearReference();
        }

        SetMatch(ShowMatchState.Confirmed, LinkSource.Owner, Text(externalId), Guard.NotBlank(name, nameof(name)), null, []);
        SetSearchedAt(nowUtc); // the name the user chose is the service's, read now
        SetDataRemovedAt(null);
        Touch(nowUtc);
    }

    /// <summary>The user marks the show as not listed at the service (the next service in the order is asked; local checks run).</summary>
    /// <param name="nowUtc">Now (UTC).</param>
    public void MarkNotListed(DateTime nowUtc)
    {
        SetMatch(ShowMatchState.NotListed, LinkSource.Owner, null, null, null, []);
        SetSearchedAt(null);
        SetDataRemovedAt(null);
        ClearReference();
        Touch(nowUtc);
    }

    /// <summary>The user withdraws a decision: the next check searches again.</summary>
    /// <param name="nowUtc">Now (UTC).</param>
    public void ResetMatch(DateTime nowUtc)
    {
        SetMatch(ShowMatchState.Unchecked, LinkSource.Search, null, null, null, []);
        SetSearchedAt(null);
        SetDataRemovedAt(null);
        ClearReference();
        Touch(nowUtc);
    }

    /// <summary>Stores freshly read facts of the linked show (replaces the cached list — public data, not the user's).</summary>
    /// <param name="reference">What the service answered.</param>
    /// <param name="nowUtc">Now (UTC).</param>
    public void ApplyReference(ShowReference reference, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(reference);
        if (!IsLinked || Text(reference.ExternalId) != ExternalId)
        {
            throw new DomainException("Reference data can only be applied to the linked show.");
        }

        SetName(reference.Name);
        Facts = new ShowFacts(
            reference.ImdbId,
            reference.Status,
            reference.FirstAirDate,
            reference.LastAirDate,
            reference.Next,
            [.. reference.Episodes.Where(e => e.Season > 0).OrderBy(e => e.Season).ThenBy(e => e.Number)]);
        SetCheckedAt(nowUtc);
        SetError(null);
        SetDataRemovedAt(null);
        Touch(nowUtc);
    }

    /// <summary>
    /// Removes the service's data for its age (TMDB's terms — <see cref="TmdbDataAgePolicy"/>): the name, the facts and the candidates of a
    /// search. Kept: the id and the link, the user's decisions and the error of the last check. A show that waited for the user's
    /// confirmation counts as not checked again (its candidates are gone). Idempotent.
    /// </summary>
    /// <param name="nowUtc">Now (UTC).</param>
    /// <returns><see langword="true"/> when anything was removed.</returns>
    public bool RemoveData(DateTime nowUtc)
    {
        if (!HoldsData)
        {
            return false;
        }

        SetName(null);
        ClearCandidates();
        SetSearchedAt(null);
        if (State == ShowMatchState.NeedsConfirmation)
        {
            SetState(ShowMatchState.Unchecked);
        }

        var error = LastError;
        ClearReference();
        SetError(error);
        SetDataRemovedAt(nowUtc);
        Touch(nowUtc);
        return true;
    }

    private void ClearReference()
    {
        Facts = null;
        SetCheckedAt(null);
        SetError(null);
    }
}

/// <summary>A film's link to one service, with what the service answered about its details (<see cref="FilmFacts"/>).</summary>
public sealed class FilmLink : ServiceLink
{
    private FilmLink(ServiceId service, DateTime nowUtc)
        : base(service, nowUtc)
    {
    }

    private FilmLink()
    {
    }

    /// <summary>Gets the film's details at the service (its series, its running time), once read.</summary>
    public FilmFacts? Facts { get; private set; }

    /// <summary>Gets the film series' id at the service, when read.</summary>
    public string? SeriesId => Facts?.SeriesId;

    /// <summary>Gets the film series' name, when read.</summary>
    public string? SeriesName => Facts?.SeriesName;

    /// <summary>Gets the running time in minutes (0 = the service has none; <see langword="null"/> = not read yet).</summary>
    public int? RuntimeMinutes => Facts?.RuntimeMinutes;

    /// <inheritdoc />
    public override bool HoldsData => Name is not null || SeriesName is not null || RuntimeMinutes is not null || Candidates.Count > 0;

    /// <inheritdoc />
    public override DateTime? DataObtainedAtUtc
    {
        get
        {
            if (!HoldsData)
            {
                return null;
            }

            if (IsLinked)
            {
                return CheckedAtUtc ?? SearchedAtUtc ?? CreatedAtUtc;
            }

            DateTime? search = Candidates.Count > 0 || Name is not null ? SearchedAtUtc ?? CreatedAtUtc : null;
            DateTime? details = SeriesName is not null || RuntimeMinutes is not null ? CheckedAtUtc ?? CreatedAtUtc : null;
            return search is { } searched && details is { } read ? (searched < read ? searched : read) : search ?? details;
        }
    }

    /// <summary>Creates an unchecked link.</summary>
    /// <param name="service">The service.</param>
    /// <param name="nowUtc">Now (UTC).</param>
    /// <returns>The link.</returns>
    public static FilmLink Create(ServiceId service, DateTime nowUtc) => new(service, nowUtc);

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

        var externalId = decision.Match is { } match ? Text(match.ExternalId) : null;
        if (externalId != ExternalId)
        {
            Facts = null;
            SetCheckedAt(null);
        }

        SetMatch(decision.State, LinkSource.Search, externalId, decision.Match?.Name, decision.Match?.Similarity,
            decision.Candidates.Select(candidate => new LinkCandidate(Text(candidate.ExternalId), candidate.Name, candidate.FirstAirYear, candidate.Similarity)));
        SetSearchedAt(decision.Match is not null || decision.Candidates.Count > 0 ? nowUtc : null);
        SetDataRemovedAt(null);
        SetError(null);
        Touch(nowUtc);
        return true;
    }

    /// <summary>
    /// Applies the media server's film: wins over the app's search, never over the user's decision (the caller checks). The same entry
    /// only records the source; another entry is linked and its details are read at the check.
    /// </summary>
    /// <param name="externalId">The entry's id from the server.</param>
    /// <param name="title">Its title at the service, when read.</param>
    /// <param name="nowUtc">Now (UTC).</param>
    public void ApplyServerMatch(int externalId, string? title, DateTime nowUtc)
    {
        if (externalId <= 0)
        {
            throw new DomainException("The film id must be positive.");
        }

        if (!IsLinked || ExternalId != Text(externalId))
        {
            Facts = null;
            SetCheckedAt(null);
            SetState(ShowMatchState.Matched);
            SetExternalId(Text(externalId));
        }

        if (!string.IsNullOrWhiteSpace(title))
        {
            SetSearchedAt(nowUtc); // the service's title, read now
        }

        SetName(string.IsNullOrWhiteSpace(title) ? Name ?? Text(externalId) : title);
        SetSource(LinkSource.MediaServer);
        ClearCandidates();
        SetError(null);
        Touch(nowUtc);
    }

    /// <summary>The user confirms an entry of the service (a candidate or a link).</summary>
    /// <param name="externalId">The entry's id.</param>
    /// <param name="title">Its title.</param>
    /// <param name="nowUtc">Now (UTC).</param>
    public void Confirm(int externalId, string title, DateTime nowUtc)
    {
        if (externalId <= 0)
        {
            throw new DomainException("The film id must be positive.");
        }

        if (ExternalId != Text(externalId))
        {
            Facts = null;
        }

        SetMatch(ShowMatchState.Confirmed, LinkSource.Owner, Text(externalId), Guard.NotBlank(title, nameof(title)), null, []);
        SetCheckedAt(null); // its series is read at the next check
        SetSearchedAt(nowUtc); // the title the user chose is the service's, read now
        SetDataRemovedAt(null);
        Touch(nowUtc);
    }

    /// <summary>The user says the film is not at the service (or not a film).</summary>
    /// <param name="nowUtc">Now (UTC).</param>
    public void MarkNotListed(DateTime nowUtc) => Clear(ShowMatchState.NotListed, LinkSource.Owner, nowUtc, clearError: false);

    /// <summary>Forgets the match: the next check searches again.</summary>
    /// <param name="nowUtc">Now (UTC).</param>
    public void ResetMatch(DateTime nowUtc) => Clear(ShowMatchState.Unchecked, LinkSource.Search, nowUtc, clearError: false);

    /// <summary>
    /// The user says the matched film is not theirs (<i>Not this film</i>): the match is removed and the film waits for the user; neither
    /// the search nor the media server matches it again until <see cref="ResetMatch"/>.
    /// </summary>
    /// <param name="nowUtc">Now (UTC).</param>
    public void Reject(DateTime nowUtc) => Clear(ShowMatchState.NeedsConfirmation, LinkSource.Owner, nowUtc, clearError: true);

    /// <summary>
    /// Links the film to the entry another id found at the service (its TMDB or IMDb id — Wikidata's items) with the running time the
    /// service gives (0 = none); ignored when the user decided the match.
    /// </summary>
    /// <param name="externalId">The entry's id (<c>Q…</c> at Wikidata).</param>
    /// <param name="runtimeMinutes">The running time, when the service has one.</param>
    /// <param name="nowUtc">Now (UTC).</param>
    /// <returns><see langword="true"/> when applied.</returns>
    public bool ApplyCrosswalk(string externalId, int? runtimeMinutes, DateTime nowUtc)
    {
        if (IsOwnerDecision)
        {
            return false;
        }

        SetMatch(ShowMatchState.Matched, LinkSource.Crosswalk, Guard.NotBlank(externalId, nameof(externalId)), Name, 1.0, []);
        Facts = new FilmFacts(null, null, runtimeMinutes is > 0 ? runtimeMinutes : 0);
        SetSearchedAt(nowUtc);
        SetCheckedAt(nowUtc);
        SetError(null);
        SetDataRemovedAt(null);
        Touch(nowUtc);
        return true;
    }

    /// <summary>Records that the service has no entry for the film's ids (asked again later); ignored when the user decided the match.</summary>
    /// <param name="nowUtc">Now (UTC).</param>
    public void RecordCrosswalkMiss(DateTime nowUtc)
    {
        if (IsOwnerDecision)
        {
            return;
        }

        SetMatch(ShowMatchState.NotFound, LinkSource.Crosswalk, null, null, null, []);
        Facts = null;
        SetSearchedAt(nowUtc);
        SetCheckedAt(null);
        SetError(null);
        Touch(nowUtc);
    }

    /// <summary>Applies the linked film's details: its series and running time.</summary>
    /// <param name="reference">The details.</param>
    /// <param name="nowUtc">Now (UTC).</param>
    public void ApplyDetails(FilmReference reference, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(reference);
        if (!IsLinked || Text(reference.ExternalId) != ExternalId)
        {
            throw new DomainException("Film details can only be applied to the linked film.");
        }

        SetName(reference.Title);
        Facts = new FilmFacts(reference.CollectionId is { } series ? Text(series) : null, reference.CollectionName, reference.RuntimeMinutes ?? 0);
        SetCheckedAt(nowUtc);
        SetError(null);
        SetDataRemovedAt(null);
        Touch(nowUtc);
    }

    /// <summary>
    /// Removes the service's data for its age (TMDB's terms — <see cref="TmdbDataAgePolicy"/>): the title, the series' name, the running
    /// time and the candidates of a search. Kept: the ids (the film's and its series'), the match and its source, the user's decisions and
    /// the error of the last check. A film that waited for the user after a search counts as not checked again; a film the user rejected
    /// keeps waiting for the user. Idempotent.
    /// </summary>
    /// <param name="nowUtc">Now (UTC).</param>
    /// <returns><see langword="true"/> when anything was removed.</returns>
    public bool RemoveData(DateTime nowUtc)
    {
        if (!HoldsData)
        {
            return false;
        }

        SetName(null);
        Facts = SeriesId is { } seriesId ? new FilmFacts(seriesId, null, null) : null;
        ClearCandidates();
        SetSearchedAt(null);
        SetCheckedAt(null);
        if (State == ShowMatchState.NeedsConfirmation && Source != LinkSource.Owner)
        {
            SetState(ShowMatchState.Unchecked);
        }

        SetDataRemovedAt(nowUtc);
        Touch(nowUtc);
        return true;
    }

    /// <summary>
    /// Records the media server's key of the film on its media-server link (Plex: <see cref="ServerFilmId.Key"/>) — the film is matched
    /// again only when the key changes (an id the service removed is not tried at every check).
    /// </summary>
    /// <param name="serverKey">The server's key.</param>
    /// <param name="nowUtc">Now (UTC).</param>
    public void RecordServerKey(string serverKey, DateTime nowUtc)
    {
        SetMatch(ShowMatchState.Matched, LinkSource.MediaServer, Guard.NotBlank(serverKey, nameof(serverKey)), null, null, []);
        Touch(nowUtc);
    }

    private void Clear(ShowMatchState state, LinkSource source, DateTime nowUtc, bool clearError)
    {
        SetMatch(state, source, null, null, null, []);
        SetSearchedAt(null);
        SetDataRemovedAt(null);
        Facts = null;
        SetCheckedAt(null);
        if (clearError)
        {
            SetError(null);
        }

        Touch(nowUtc);
    }
}
