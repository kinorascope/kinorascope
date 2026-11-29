using Kinorascope.Domain.Common;

namespace Kinorascope.Domain.Collection;

/// <summary>
/// A series of the catalogue (show title + year of a series library): the user's decisions about it and its links to the online services
/// — one <see cref="ShowLink"/> per service with that service's match and facts. The gap list itself is never stored — it is
/// computed live from the present episodes by <see cref="SeriesGapPolicy"/>. User decisions (a confirmed match, "not listed", ignores,
/// numbering, the user's IMDb id) are never changed by an automatic check.
/// </summary>
public sealed class TrackedShow : AggregateRoot<TrackedShowId>
{
    private List<ShowLink> _links = [];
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

    /// <summary>Gets the show's links to the services (one per service).</summary>
    public IReadOnlyList<ShowLink> Links => _links;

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

    /// <summary>Gets the IMDb id the user entered (preferred to the one of a service, e.g. when a service files the show as a season of
    /// another show).</summary>
    public string? OwnerImdbId { get; private set; }

    /// <summary>Gets the creation time.</summary>
    public DateTime CreatedAtUtc { get; private set; }

    /// <summary>Gets the last change.</summary>
    public DateTime UpdatedAtUtc { get; private set; }

    /// <summary>Starts tracking a show of the catalogue.</summary>
    /// <param name="libraryId">Series library.</param>
    /// <param name="showTitle">Show title.</param>
    /// <param name="showYear">Show year.</param>
    /// <param name="nowUtc">Current time.</param>
    /// <returns>The tracked show.</returns>
    public static TrackedShow Track(LibraryId libraryId, string showTitle, int? showYear, DateTime nowUtc) =>
        new(TrackedShowId.New(), libraryId, Guard.NotBlank(showTitle, nameof(showTitle)), showYear, Guard.Utc(nowUtc, nameof(nowUtc)));

    /// <summary>Returns the show's link to a service, or <see langword="null"/> when it has none yet.</summary>
    /// <param name="service">The service.</param>
    /// <returns>The link.</returns>
    public ShowLink? LinkAt(ServiceId service) => _links.FirstOrDefault(link => link.Service == service);

    /// <summary>
    /// Returns the link that answers for the show among services in an order: the first one that has the show — linked, or
    /// waiting for the user's choice; when none has it, the first one that has a link at all (not found, not listed), else none.
    /// </summary>
    /// <param name="order">The services in the user's order (the ones turned on).</param>
    /// <returns>The link.</returns>
    public ShowLink? AnsweringLink(IEnumerable<ServiceId> order)
    {
        ArgumentNullException.ThrowIfNull(order);
        var links = order.Select(LinkAt).OfType<ShowLink>().ToList();
        return links.FirstOrDefault(HasTheShow) ?? links.FirstOrDefault();
    }

    /// <summary>Returns whether a link has the show — linked, or with candidates waiting for the user.</summary>
    /// <param name="link">The link.</param>
    /// <returns><see langword="true"/> when the service knows the show.</returns>
    public static bool HasTheShow(ShowLink? link) => link is { IsLinked: true } or { State: ShowMatchState.NeedsConfirmation };

    /// <summary>Gets the IMDb id the show is known by: the user's own, else the one a service gave (in the order given).</summary>
    /// <param name="order">The services to look through.</param>
    /// <returns>The id (<c>tt…</c>), or <see langword="null"/>.</returns>
    public string? KnownImdbId(IEnumerable<ServiceId> order)
    {
        ArgumentNullException.ThrowIfNull(order);
        return OwnerImdbId ?? order.Select(LinkAt).Select(link => link?.Facts?.ImdbId).FirstOrDefault(id => !string.IsNullOrWhiteSpace(id));
    }

    /// <summary>Links the show at a service to the entry its IMDb id found there — ignored when the user decided that match.</summary>
    /// <param name="service">The service.</param>
    /// <param name="hit">The entry found.</param>
    /// <param name="nowUtc">Current time.</param>
    /// <returns><see langword="true"/> when applied.</returns>
    public bool ApplyCrosswalk(ServiceId service, ShowSearchHit hit, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(hit);
        var applied = Link(service, nowUtc).ApplyCrosswalk(hit.ExternalId, hit.Name, nowUtc);
        if (applied)
        {
            Touch(nowUtc);
        }

        return applied;
    }

    /// <summary>Applies the result of an automatic search at a service — ignored when the user has decided that match.</summary>
    /// <param name="service">The service.</param>
    /// <param name="decision">The match decision.</param>
    /// <param name="nowUtc">Current time.</param>
    /// <returns><see langword="true"/> when the match was applied.</returns>
    public bool ApplyAutomaticMatch(ServiceId service, ShowMatchDecision decision, DateTime nowUtc)
    {
        var applied = Link(service, nowUtc).ApplyAutomaticMatch(decision, nowUtc);
        if (applied)
        {
            Touch(nowUtc);
        }

        return applied;
    }

    /// <summary>The user links the show to an entry of a service.</summary>
    /// <param name="service">The service.</param>
    /// <param name="externalId">The entry's id.</param>
    /// <param name="name">Its name.</param>
    /// <param name="nowUtc">Current time.</param>
    public void Confirm(ServiceId service, int externalId, string name, DateTime nowUtc)
    {
        Link(service, nowUtc).Confirm(externalId, name, nowUtc);
        Touch(nowUtc);
    }

    /// <summary>The user marks the show as not listed at a service (only local checks run when no other service has it).</summary>
    /// <param name="service">The service.</param>
    /// <param name="nowUtc">Current time.</param>
    public void MarkNotListed(ServiceId service, DateTime nowUtc)
    {
        Link(service, nowUtc).MarkNotListed(nowUtc);
        Touch(nowUtc);
    }

    /// <summary>The user withdraws a decision at a service: the next check searches again.</summary>
    /// <param name="service">The service.</param>
    /// <param name="nowUtc">Current time.</param>
    public void ResetMatch(ServiceId service, DateTime nowUtc)
    {
        Link(service, nowUtc).ResetMatch(nowUtc);
        Touch(nowUtc);
    }

    /// <summary>Stores freshly downloaded facts of the linked show at a service (public data, not the user's).</summary>
    /// <param name="service">The service.</param>
    /// <param name="reference">What the service answered.</param>
    /// <param name="nowUtc">Current time.</param>
    public void ApplyReference(ServiceId service, ShowReference reference, DateTime nowUtc)
    {
        (LinkAt(service) ?? throw new DomainException("Reference data can only be applied to the linked show.")).ApplyReference(reference, nowUtc);
        Touch(nowUtc);
    }

    /// <summary>Records a failed check at a service (the cached data stays).</summary>
    /// <param name="service">The service.</param>
    /// <param name="error">The error.</param>
    /// <param name="nowUtc">Current time.</param>
    public void RecordCheckFailure(ServiceId service, string error, DateTime nowUtc)
    {
        Link(service, nowUtc).RecordCheckFailure(error, nowUtc);
        Touch(nowUtc);
    }

    /// <summary>Removes a service's data held for the show for its age (<see cref="ShowLink.RemoveData"/>). Idempotent.</summary>
    /// <param name="service">The service.</param>
    /// <param name="nowUtc">Current time.</param>
    /// <returns><see langword="true"/> when anything was removed.</returns>
    public bool RemoveServiceData(ServiceId service, DateTime nowUtc)
    {
        if (LinkAt(service) is not { } link || !link.RemoveData(nowUtc))
        {
            return false;
        }

        Touch(nowUtc);
        return true;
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
    /// The user chooses how the files are compared with the reference episodes — never changed by a check; a different link,
    /// "search again" or "not listed" keep it.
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

    private ShowLink Link(ServiceId service, DateTime nowUtc)
    {
        if (LinkAt(service) is { } link)
        {
            return link;
        }

        var created = ShowLink.Create(service, nowUtc);
        _links.Add(created);
        return created;
    }

    private void Touch(DateTime nowUtc) => UpdatedAtUtc = Guard.Utc(nowUtc, nameof(nowUtc));
}
