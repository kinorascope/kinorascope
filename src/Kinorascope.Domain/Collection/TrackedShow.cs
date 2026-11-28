using Kinorascope.Domain.Common;

namespace Kinorascope.Domain.Collection;

/// <summary>
/// A series of the catalogue (show title + year of a series library) linked to the reference database, with the cached
/// reference data and the user's decisions. The gap list itself is never stored — it is computed live from the
/// present episodes by <see cref="SeriesGapPolicy"/>. Owner decisions (confirmed match, "not listed", ignores) are never
/// changed by an automatic check.
/// </summary>
public sealed class TrackedShow : AggregateRoot<TrackedShowId>
{
    private List<ReferenceEpisode> _episodes = [];
    private List<ShowCandidate> _candidates = [];
    private List<GapIgnore> _ignores = [];
    private List<SeasonMapping> _seasonTable = [];

    private TrackedShow(TrackedShowId id, LibraryId libraryId, string showTitle, int? showYear, DateTime nowUtc)
        : base(id)
    {
        LibraryId = libraryId;
        ShowTitle = showTitle;
        ShowYear = showYear;
        CreatedAtUtc = nowUtc;
        UpdatedAtUtc = nowUtc;
    }

    /// <summary>Constructor used only by the persistence layer.</summary>
    private TrackedShow()
    {
        ShowTitle = string.Empty;
    }

    /// <summary>Gets the series library.</summary>
    public LibraryId LibraryId { get; private set; }

    /// <summary>Gets the show title as parsed from the catalogue (<c>Show (Year)</c> folder).</summary>
    public string ShowTitle { get; private set; }

    /// <summary>Gets the show year from the folder name.</summary>
    public int? ShowYear { get; private set; }

    /// <summary>Gets the match state.</summary>
    public ShowMatchState MatchState { get; private set; }

    /// <summary>Gets the id in the reference database.</summary>
    public int? ExternalId { get; private set; }

    /// <summary>Gets the name in the reference database.</summary>
    public string? ExternalName { get; private set; }

    /// <summary>Gets the IMDb id.</summary>
    public string? ImdbId { get; private set; }

    /// <summary>Gets the title similarity of the automatic match (0–1).</summary>
    public double? MatchSimilarity { get; private set; }

    /// <summary>Gets the candidates waiting for the user's confirmation.</summary>
    public IReadOnlyList<ShowCandidate> Candidates => _candidates;

    /// <summary>Gets the production status.</summary>
    public ShowStatus Status { get; private set; }

    /// <summary>Gets the first air date.</summary>
    public DateOnly? FirstAirDate { get; private set; }

    /// <summary>Gets the last air date.</summary>
    public DateOnly? LastAirDate { get; private set; }

    /// <summary>Gets the next announced episode.</summary>
    public NextEpisodeInfo? NextEpisode { get; private set; }

    /// <summary>Gets the cached reference episodes (regular seasons).</summary>
    public IReadOnlyList<ReferenceEpisode> Episodes => _episodes;

    /// <summary>Gets when the reference data was last downloaded.</summary>
    public DateTime? CheckedAtUtc { get; private set; }

    /// <summary>Gets the error of the last failed check.</summary>
    public string? LastError { get; private set; }

    /// <summary>Gets a value indicating whether the user ignores the whole show.</summary>
    public bool IsIgnored { get; private set; }

    /// <summary>Gets the user's note on an ignored show.</summary>
    public string? IgnoreNote { get; private set; }

    /// <summary>Gets the user's ignored seasons and episodes.</summary>
    public IReadOnlyList<GapIgnore> Ignores => _ignores;

    /// <summary>Gets how the user's files are compared with the reference episodes.</summary>
    public EpisodeNumberingMode NumberingMode { get; private set; }

    /// <summary>Gets the user's season table (kept when another mode is chosen).</summary>
    public IReadOnlyList<SeasonMapping> SeasonTable => _seasonTable;

    /// <summary>Gets the IMDb id the user entered (preferred to the one of the reference database, e.g. when the reference
    /// files the show as a season of another show).</summary>
    public string? OwnerImdbId { get; private set; }

    /// <summary>Gets the creation time.</summary>
    public DateTime CreatedAtUtc { get; private set; }

    /// <summary>Gets the last change.</summary>
    public DateTime UpdatedAtUtc { get; private set; }

    /// <summary>Gets when the search answer the show holds (the matched name, the candidates) was stored, or <see langword="null"/>.</summary>
    public DateTime? SearchedAtUtc { get; private set; }

    /// <summary>
    /// Gets when the show's TMDB data was removed because it could not be refreshed for six months (<see cref="TmdbDataAgePolicy"/>) —
    /// the show needs a new check; <see langword="null"/> once it was read again or the user decided.
    /// </summary>
    public DateTime? TmdbDataRemovedAtUtc { get; private set; }

    /// <summary>Gets a value indicating whether the show is linked to a reference entry.</summary>
    public bool IsLinked => ExternalId is not null && MatchState is ShowMatchState.Matched or ShowMatchState.Confirmed;

    /// <summary>Gets a value indicating whether the match is the user's decision.</summary>
    public bool IsOwnerDecision => MatchState is ShowMatchState.Confirmed or ShowMatchState.NotListed;

    /// <summary>
    /// Gets a value indicating whether the show holds anything TMDB answered: its name, IMDb id, status, dates, next episode,
    /// episode list or the candidates of a search. The TMDB id is the link, not an answer (kept in every case).
    /// </summary>
    public bool HoldsTmdbData =>
        ExternalName is not null || ImdbId is not null || Status != ShowStatus.Unknown || FirstAirDate is not null || LastAirDate is not null ||
        NextEpisode is not null || _episodes.Count > 0 || _candidates.Count > 0 || CheckedAtUtc is not null;

    /// <summary>
    /// Gets when the oldest TMDB answer the show holds was obtained (a read of the linked show renews all of it), or
    /// <see langword="null"/> when it holds none. A row from before the time of a search was stored counts from its creation.
    /// </summary>
    public DateTime? TmdbDataObtainedAtUtc =>
        !HoldsTmdbData ? null
        : IsLinked && CheckedAtUtc is { } checkedAt ? checkedAt
        : SearchedAtUtc ?? CheckedAtUtc ?? CreatedAtUtc;

    /// <summary>Starts tracking a show of the catalogue.</summary>
    /// <param name="libraryId">Series library.</param>
    /// <param name="showTitle">Show title.</param>
    /// <param name="showYear">Show year.</param>
    /// <param name="nowUtc">Current time.</param>
    /// <returns>The tracked show.</returns>
    public static TrackedShow Track(LibraryId libraryId, string showTitle, int? showYear, DateTime nowUtc) =>
        new(TrackedShowId.New(), libraryId, Guard.NotBlank(showTitle, nameof(showTitle)), showYear, Guard.Utc(nowUtc, nameof(nowUtc)));

    /// <summary>Applies the result of an automatic search — ignored when the user has decided the match.</summary>
    /// <param name="decision">The match decision.</param>
    /// <param name="nowUtc">Current time.</param>
    /// <returns><see langword="true"/> when the match was applied.</returns>
    public bool ApplyAutomaticMatch(ShowMatchDecision decision, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(decision);
        if (IsOwnerDecision)
        {
            return false;
        }

        var changedShow = decision.Match?.ExternalId != ExternalId;
        MatchState = decision.State;
        ExternalId = decision.Match?.ExternalId;
        ExternalName = decision.Match?.Name;
        MatchSimilarity = decision.Match?.Similarity;
        _candidates = [.. decision.Candidates];
        SearchedAtUtc = decision.Match is not null || decision.Candidates.Count > 0 ? Guard.Utc(nowUtc, nameof(nowUtc)) : null;
        TmdbDataRemovedAtUtc = null;
        if (changedShow)
        {
            ClearReference();
        }

        Touch(nowUtc);
        return true;
    }

    /// <summary>The user links the show to a reference entry.</summary>
    /// <param name="externalId">Id in the reference database.</param>
    /// <param name="name">Name in the reference database.</param>
    /// <param name="nowUtc">Current time.</param>
    public void Confirm(int externalId, string name, DateTime nowUtc)
    {
        if (externalId <= 0)
        {
            throw new DomainException("The reference id must be positive.");
        }

        if (ExternalId != externalId)
        {
            ClearReference();
        }

        MatchState = ShowMatchState.Confirmed;
        ExternalId = externalId;
        ExternalName = Guard.NotBlank(name, nameof(name));
        MatchSimilarity = null;
        _candidates = [];
        SearchedAtUtc = Guard.Utc(nowUtc, nameof(nowUtc)); // the name the user chose is TMDB's, read now
        TmdbDataRemovedAtUtc = null;
        Touch(nowUtc);
    }

    /// <summary>The user marks the show as not listed in the reference database (only local checks run).</summary>
    /// <param name="nowUtc">Current time.</param>
    public void MarkNotListed(DateTime nowUtc)
    {
        MatchState = ShowMatchState.NotListed;
        ExternalId = null;
        ExternalName = null;
        MatchSimilarity = null;
        _candidates = [];
        SearchedAtUtc = null;
        TmdbDataRemovedAtUtc = null;
        ClearReference();
        Touch(nowUtc);
    }

    /// <summary>The user withdraws a decision: the next check searches again.</summary>
    /// <param name="nowUtc">Current time.</param>
    public void ResetMatch(DateTime nowUtc)
    {
        MatchState = ShowMatchState.Unchecked;
        ExternalId = null;
        ExternalName = null;
        MatchSimilarity = null;
        _candidates = [];
        SearchedAtUtc = null;
        TmdbDataRemovedAtUtc = null;
        ClearReference();
        Touch(nowUtc);
    }

    /// <summary>
    /// Removes the show's TMDB data because it could not be refreshed for six months (TMDB's terms — <see cref="TmdbDataAgePolicy"/>):
    /// the name, IMDb id, status, dates, next episode, episode list and the candidates of a search. Kept: the TMDB id and the link, the
    /// user's decisions (confirmed match, not listed, ignores, numbering and season table, the user's IMDb id) and the error of the last
    /// check. A show that waited for the user's confirmation counts as not checked again (its candidates are gone). The show then
    /// needs a new check (<see cref="TmdbDataRemovedAtUtc"/>). Idempotent.
    /// </summary>
    /// <param name="nowUtc">Current time.</param>
    /// <returns><see langword="true"/> when anything was removed.</returns>
    public bool RemoveTmdbData(DateTime nowUtc)
    {
        if (!HoldsTmdbData)
        {
            return false;
        }

        ExternalName = null;
        _candidates = [];
        SearchedAtUtc = null;
        if (MatchState == ShowMatchState.NeedsConfirmation)
        {
            MatchState = ShowMatchState.Unchecked;
        }

        var error = LastError;
        ClearReference();
        LastError = error;
        TmdbDataRemovedAtUtc = Guard.Utc(nowUtc, nameof(nowUtc));
        Touch(nowUtc);
        return true;
    }

    /// <summary>Stores freshly downloaded reference data (replaces the cached list — public data, not the user's).</summary>
    /// <param name="reference">The reference data.</param>
    /// <param name="nowUtc">Current time.</param>
    public void ApplyReference(ShowReference reference, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(reference);
        if (!IsLinked || reference.ExternalId != ExternalId)
        {
            throw new DomainException("Reference data can only be applied to the linked show.");
        }

        ExternalName = reference.Name;
        ImdbId = reference.ImdbId;
        Status = reference.Status;
        FirstAirDate = reference.FirstAirDate;
        LastAirDate = reference.LastAirDate;
        NextEpisode = reference.Next;
        _episodes = [.. reference.Episodes.Where(e => e.Season > 0).OrderBy(e => e.Season).ThenBy(e => e.Number)];
        CheckedAtUtc = Guard.Utc(nowUtc, nameof(nowUtc));
        LastError = null;
        TmdbDataRemovedAtUtc = null;
        Touch(nowUtc);
    }

    /// <summary>Records a failed check (the cached data stays).</summary>
    /// <param name="error">The error.</param>
    /// <param name="nowUtc">Current time.</param>
    public void RecordCheckFailure(string error, DateTime nowUtc)
    {
        LastError = string.IsNullOrWhiteSpace(error) ? "Unknown error" : error.Trim();
        Touch(nowUtc);
    }

    /// <summary>The user ignores or un-ignores the whole show.</summary>
    /// <param name="ignored">Ignore it.</param>
    /// <param name="note">Optional note.</param>
    /// <param name="nowUtc">Current time.</param>
    public void SetIgnored(bool ignored, string? note, DateTime nowUtc)
    {
        IsIgnored = ignored;
        IgnoreNote = ignored && !string.IsNullOrWhiteSpace(note) ? note.Trim() : null;
        Touch(nowUtc);
    }

    /// <summary>The user ignores a season (<paramref name="episode"/> = <see langword="null"/>) or one episode.</summary>
    /// <param name="season">Season.</param>
    /// <param name="episode">Episode, or <see langword="null"/> for the whole season.</param>
    /// <param name="note">Optional note.</param>
    /// <param name="nowUtc">Current time.</param>
    public void IgnoreGap(int season, int? episode, string? note, DateTime nowUtc)
    {
        Guard.InRange(season, 1, 999, nameof(season));
        var scope = episode is null ? GapIgnoreScope.Season : GapIgnoreScope.Episode;
        _ignores = [.. _ignores.Where(i => !(i.Scope == scope && i.Season == season && i.Episode == episode)),
            new GapIgnore(scope, season, episode, string.IsNullOrWhiteSpace(note) ? null : note.Trim(), Guard.Utc(nowUtc, nameof(nowUtc)))];
        Touch(nowUtc);
    }

    /// <summary>The user withdraws an ignore entry.</summary>
    /// <param name="season">Season.</param>
    /// <param name="episode">Episode, or <see langword="null"/> for the season entry.</param>
    /// <param name="nowUtc">Current time.</param>
    public void RemoveGapIgnore(int season, int? episode, DateTime nowUtc)
    {
        var scope = episode is null ? GapIgnoreScope.Season : GapIgnoreScope.Episode;
        _ignores = [.. _ignores.Where(i => !(i.Scope == scope && i.Season == season && i.Episode == episode))];
        Touch(nowUtc);
    }

    /// <summary>
    /// The user chooses how the files are compared with the reference episodes — never changed by a check; a
    /// different link, "search again" or "not on TMDB" keep it.
    /// </summary>
    /// <param name="mode">The numbering mode.</param>
    /// <param name="table">The season table (required for <see cref="EpisodeNumberingMode.SeasonTable"/>; kept otherwise).</param>
    /// <param name="nowUtc">Current time.</param>
    public void SetNumbering(EpisodeNumberingMode mode, IReadOnlyList<SeasonMapping> table, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(table);
        if (!Enum.IsDefined(mode))
        {
            throw new DomainException($"Unknown numbering mode {mode}.");
        }

        EpisodeNumberingPolicy.Validate(table);
        if (mode == EpisodeNumberingMode.SeasonTable && table.Count == 0)
        {
            throw new DomainException("The season table needs at least one row.");
        }

        NumberingMode = mode;
        _seasonTable = [.. table.OrderBy(r => r.LocalSeason).ThenBy(r => r.LocalFromEpisode)];
        Touch(nowUtc);
    }

    /// <summary>The user enters (or clears) the IMDb id of the show.</summary>
    /// <param name="imdbId"><c>tt</c> + 6–10 digits, or <see langword="null"/> / blank to clear.</param>
    /// <param name="nowUtc">Current time.</param>
    public void SetOwnerImdbId(string? imdbId, DateTime nowUtc)
    {
        var value = string.IsNullOrWhiteSpace(imdbId) ? null : imdbId.Trim().ToLowerInvariant();
        if (value is not null && (value.Length is < 8 or > 12 || !value.StartsWith("tt", StringComparison.Ordinal) || !value[2..].All(char.IsAsciiDigit)))
        {
            throw new DomainException("An IMDb id is tt followed by 6–10 digits, e.g. tt1234567.");
        }

        OwnerImdbId = value;
        Touch(nowUtc);
    }

    private void ClearReference()
    {
        ImdbId = null;
        Status = ShowStatus.Unknown;
        FirstAirDate = null;
        LastAirDate = null;
        NextEpisode = null;
        _episodes = [];
        CheckedAtUtc = null;
        LastError = null;
    }

    private void Touch(DateTime nowUtc) => UpdatedAtUtc = Guard.Utc(nowUtc, nameof(nowUtc));
}
