using Kinorascope.Application.Abstractions;
using Kinorascope.Application.OnlineServices;
using Kinorascope.Domain.Collection;
using Kinorascope.Domain.Common;

namespace Kinorascope.Application.Collection;

/// <summary>One season of a show as the completeness page shows it.</summary>
/// <param name="Season">Season number.</param>
/// <param name="AiredEpisodes">Aired regular episodes (0 when the season is only in the catalogue).</param>
/// <param name="OwnedEpisodes">Episode numbers the user has in this season.</param>
/// <param name="Missing">Missing episodes (a whole season when the user has none of it).</param>
/// <param name="InDoubleFile">Episodes probably inside a double-length file.</param>
/// <param name="IsIgnored">The user ignores the season.</param>
public sealed record SeasonLine(int Season, int AiredEpisodes, int OwnedEpisodes, IReadOnlyList<EpisodeGap> Missing, IReadOnlyList<EpisodeGap> InDoubleFile, bool IsIgnored);

/// <summary>What one numbering mode gives for a show, so the user can compare before choosing.</summary>
/// <param name="Mode">The mode.</param>
/// <param name="OwnedAired">Aired episodes the user has when compared this way.</param>
/// <param name="Aired">Aired episodes (ignored ones excluded).</param>
/// <param name="UnplacedFiles">Files that cannot be placed this way.</param>
public sealed record NumberingOption(EpisodeNumberingMode Mode, int OwnedAired, int Aired, int UnplacedFiles);

/// <summary>Another folder of the catalogue linked to the same reference show, with the reference seasons it answers for.</summary>
/// <param name="Key">The folder.</param>
/// <param name="Seasons">Reference seasons that folder answers for.</param>
public sealed record SharedFolder(ShowKey Key, IReadOnlyList<int> Seasons)
{
    /// <summary>Gets the display title, e.g. <c>Orrery - The Long Orbit (2014)</c>.</summary>
    public string DisplayTitle => Key.ShowYear is { } year ? $"{Key.ShowTitle} ({year})" : Key.ShowTitle;
}

/// <summary>One show of the completeness page.</summary>
/// <param name="Key">Identity in the catalogue.</param>
/// <param name="LibraryName">Library name.</param>
/// <param name="OwnedFiles">Episode files in the catalogue.</param>
/// <param name="OwnedSeasons">Seasons the user has.</param>
/// <param name="MatchState">Match state at the answering service.</param>
/// <param name="ExternalId">Id at the answering service.</param>
/// <param name="ExternalName">Name at the answering service.</param>
/// <param name="ReferencePage">Web page in the reference database.</param>
/// <param name="ImdbId">IMDb id of the reference database.</param>
/// <param name="Status">Production status.</param>
/// <param name="FirstAirDate">First air date.</param>
/// <param name="LastAirDate">Last air date.</param>
/// <param name="Next">The next announced episode.</param>
/// <param name="CheckedAtUtc">Last check.</param>
/// <param name="LastError">Error of the last check.</param>
/// <param name="IsIgnored">The user ignores the show.</param>
/// <param name="IgnoreNote">The user's note.</param>
/// <param name="Ignores">Ignored seasons and episodes.</param>
/// <param name="Candidates">Candidates waiting for the user.</param>
/// <param name="Gaps">What is missing (computed now).</param>
/// <param name="Seasons">Per-season view (reference numbering).</param>
/// <param name="NumberingMayDiffer">The user has at least as many episodes as have aired, yet gaps show up — the files are most
/// likely numbered differently from TMDB (another season split or episode order, e.g. a Netflix re-cut).</param>
/// <param name="NumberingMode">How the files are compared with the reference.</param>
/// <param name="SeasonTable">The user's season table.</param>
/// <param name="NumberingOptions">What each numbering mode gives (empty without reference data).</param>
/// <param name="UnplacedFiles">Files the chosen numbering cannot place (not counted).</param>
/// <param name="SharedWith">Other folders linked to the same reference show and the seasons they answer for.</param>
/// <param name="OwnerImdbId">IMDb id entered by the user.</param>
/// <param name="DataRemovedAtUtc">When the show's data at the answering service was removed for its age (TMDB's six months) — the show
/// needs a new check — or <see langword="null"/>.</param>
/// <param name="Source">The service that answers for the show (its match, facts and candidates), or <see langword="null"/>.</param>
public sealed record ShowCompletenessRow(
    ShowKey Key,
    string LibraryName,
    int OwnedFiles,
    int OwnedSeasons,
    ShowMatchState MatchState,
    string? ExternalId,
    string? ExternalName,
    Uri? ReferencePage,
    string? ImdbId,
    ShowStatus Status,
    DateOnly? FirstAirDate,
    DateOnly? LastAirDate,
    NextEpisodeInfo? Next,
    DateTime? CheckedAtUtc,
    string? LastError,
    bool IsIgnored,
    string? IgnoreNote,
    IReadOnlyList<GapIgnore> Ignores,
    IReadOnlyList<LinkCandidate> Candidates,
    SeriesGaps Gaps,
    IReadOnlyList<SeasonLine> Seasons,
    bool NumberingMayDiffer,
    EpisodeNumberingMode NumberingMode,
    IReadOnlyList<SeasonMapping> SeasonTable,
    IReadOnlyList<NumberingOption> NumberingOptions,
    int UnplacedFiles,
    IReadOnlyList<SharedFolder> SharedWith,
    string? OwnerImdbId,
    DateTime? DataRemovedAtUtc = null,
    ServiceId? Source = null)
{
    /// <summary>Gets the display title, e.g. <c>Driftwood Isle (2004)</c>.</summary>
    public string DisplayTitle => Key.ShowYear is { } year ? $"{Key.ShowTitle} ({year})" : Key.ShowTitle;

    /// <summary>Gets a value indicating whether reference data has been downloaded.</summary>
    public bool HasReference => CheckedAtUtc is not null && MatchState is ShowMatchState.Matched or ShowMatchState.Confirmed;

    /// <summary>Gets a value indicating whether the show's data was removed (too old, not refreshed) and the show needs a new check.</summary>
    public bool NeedsNewCheck => DataRemovedAtUtc is not null;

    /// <summary>Gets the IMDb id to open: the user's, else the one of the reference database.</summary>
    public string? EffectiveImdbId => OwnerImdbId ?? ImdbId;

    /// <summary>Gets the IMDb page.</summary>
    public Uri? ImdbPage => EffectiveImdbId is { } id ? new Uri($"https://www.imdb.com/title/{id}/") : null;
}

/// <summary>Counts for the summary of the completeness page.</summary>
/// <param name="Shows">Shows in the catalogue.</param>
/// <param name="Checked">Shows with reference data.</param>
/// <param name="Running">Running or planned shows.</param>
/// <param name="Complete">Checked shows with nothing missing.</param>
/// <param name="WithNewSeasons">Shows with new seasons.</param>
/// <param name="WithGaps">Shows with missing seasons or episodes (new seasons included).</param>
/// <param name="MissingEpisodes">Missing aired episodes in total.</param>
/// <param name="NeedsConfirmation">Shows waiting for the user.</param>
/// <param name="NotListed">Shows not found or not listed in the reference database.</param>
/// <param name="Unchecked">Shows never checked.</param>
/// <param name="Ignored">Ignored shows.</param>
/// <param name="ToCheckAgain">Shows whose TMDB data was removed (too old, not refreshed) — they need a new check.</param>
public sealed record SeriesCompletenessSummary(
    int Shows, int Checked, int Running, int Complete, int WithNewSeasons, int WithGaps, int MissingEpisodes, int NeedsConfirmation, int NotListed,
    int Unchecked, int Ignored, int ToCheckAgain = 0);

/// <summary>Everything the completeness page shows.</summary>
/// <param name="Shows">Shows ordered by title.</param>
/// <param name="Summary">Counts.</param>
/// <param name="SourceConfigured">Whether a key for the reference database is set.</param>
/// <param name="SourceName">Name of the reference database.</param>
public sealed record SeriesCompletenessOverview(IReadOnlyList<ShowCompletenessRow> Shows, SeriesCompletenessSummary Summary, bool SourceConfigured, string SourceName);

/// <summary>
/// Builds the completeness page: every show of the catalogue with its gaps, computed now from the present
/// episodes and the cached reference data — after <em>Sync libraries</em> an added episode is gone from the list without a
/// new check. The files are first translated into the reference numbering the user chose; folders linked to the
/// same reference show split its seasons (<see cref="SharedReferencePolicy"/>). Read-only.
/// </summary>
/// <param name="owned">Owned episodes of the catalogue.</param>
/// <param name="shows">Tracked shows.</param>
/// <param name="sources">The reference databases (the first one turned on that knows shows' episodes: its links, name and key state).</param>
/// <param name="clock">Clock.</param>
public sealed class GetSeriesCompletenessHandler(IOwnedEpisodeReadModel owned, ITrackedShowRepository shows, MetadataSources sources, IClock clock)
{
    private readonly IReadOnlyList<ISeriesMetadataSource> _sources = sources.ShowSources(ServiceCapability.ShowEpisodes);

    private static readonly EpisodeNumberingMode[] Modes =
        [EpisodeNumberingMode.FileNumbers, EpisodeNumberingMode.Titles, EpisodeNumberingMode.Order, EpisodeNumberingMode.SeasonTable];

    /// <summary>Loads the overview.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The overview.</returns>
    public async Task<SeriesCompletenessOverview> HandleAsync(CancellationToken cancellationToken)
    {
        var ownedShows = await owned.GetOwnedShowsAsync(cancellationToken).ConfigureAwait(false);
        var tracked = await shows.GetAllAsync(cancellationToken).ConfigureAwait(false);
        var today = DateOnly.FromDateTime(clock.UtcNow.ToLocalTime());
        var order = _sources.Select(source => source.Service).ToList();
        var folders = ownedShows.Select(o => Folder.Create(o, tracked.FirstOrDefault(o.Key.Matches), order, Splits)).ToList();
        var groups = folders
            .Where(f => f.Reference.Count > 0)
            .GroupBy(f => $"{f.Link!.Service}|{f.Link.ExternalId}", StringComparer.Ordinal)
            .Where(g => g.Count() > 1)
            .SelectMany(g => g.Select(f => (Folder: f, Group: g.ToList())))
            .ToDictionary(x => x.Folder.Show.Key, x => x.Group);
        var rows = folders
            .Select(f => BuildRow(f, groups.GetValueOrDefault(f.Show.Key), today))
            .OrderBy(r => r.Key.ShowTitle, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(r => r.Key.ShowYear)
            .ToList();

        var active = rows.Where(r => !r.IsIgnored).ToList();
        var summary = new SeriesCompletenessSummary(
            rows.Count,
            active.Count(r => r.HasReference),
            active.Count(r => r.HasReference && r.Status is ShowStatus.Running or ShowStatus.Planned),
            active.Count(r => r.HasReference && r.Gaps.IsComplete),
            active.Count(r => r.Gaps.NewSeasons.Count > 0),
            active.Count(r => !r.Gaps.IsComplete),
            active.Sum(r => r.Gaps.MissingEpisodeCount),
            active.Count(r => r.MatchState == ShowMatchState.NeedsConfirmation),
            active.Count(r => r.MatchState is ShowMatchState.NotFound or ShowMatchState.NotListed),
            active.Count(r => r.MatchState == ShowMatchState.Unchecked),
            rows.Count - active.Count,
            active.Count(r => r.NeedsNewCheck));
        return new SeriesCompletenessOverview(rows, summary, _sources.Any(source => source.IsConfigured), _sources.FirstOrDefault()?.Name ?? string.Empty);
    }

    /// <summary>Whether a service numbers the halves of a two-part episode on its own.</summary>
    private bool Splits(ServiceId service) => _sources.FirstOrDefault(source => source.Service == service)?.SplitsTwoPartEpisodes == true;

    private ShowCompletenessRow BuildRow(Folder folder, List<Folder>? group, DateOnly today)
    {
        var (show, tracked, link, reference, numbered) = folder;
        var ignores = tracked?.Ignores ?? [];
        var scoped = reference;
        var options = new List<NumberingOption>();
        SeriesGaps gaps;
        if (tracked is not null && reference.Count > 0)
        {
            scoped = Scope(folder, group, numbered);
            gaps = SeriesGapPolicy.Evaluate(numbered.Episodes, scoped, ignores, today);
            foreach (var mode in Modes.Where(m => m != EpisodeNumberingMode.SeasonTable || tracked.SeasonTable.Count > 0))
            {
                if (mode == tracked.NumberingMode)
                {
                    options.Add(new NumberingOption(mode, gaps.OwnedAiredEpisodes, gaps.AiredEpisodes, numbered.UnplacedFiles));
                    continue;
                }

                var alternative = Folder.Number(mode, tracked.SeasonTable, show.Episodes, reference, link is not null && Splits(link.Service));
                var result = SeriesGapPolicy.Evaluate(alternative.Episodes, Scope(folder, group, alternative), ignores, today);
                options.Add(new NumberingOption(mode, result.OwnedAiredEpisodes, result.AiredEpisodes, alternative.UnplacedFiles));
            }
        }
        else
        {
            gaps = SeriesGapPolicy.EvaluateLocal(show.Episodes, ignores);
        }

        var sharedWith = group is null
            ? []
            : group.Where(f => !ReferenceEquals(f, folder))
                .Select(f => new SharedFolder(f.Show.Key, [.. Scope(f, group, f.Numbered).Select(e => e.Season).Distinct().Order()]))
                .ToList();
        return new ShowCompletenessRow(
            show.Key,
            show.LibraryName,
            show.Episodes.Count,
            show.Episodes.Select(e => e.Season).Where(s => s > 0).Distinct().Count(),
            link?.State ?? ShowMatchState.Unchecked,
            link?.ExternalId,
            link?.Name,
            link?.NumericId() is { } id ? sources.BuiltInShowSource(link.Service).ShowPage(id) : null,
            link?.Facts?.ImdbId,
            link?.Status ?? ShowStatus.Unknown,
            link?.Facts?.FirstAirDate,
            link?.Facts?.LastAirDate,
            link?.Facts?.Next,
            link?.CheckedAtUtc,
            link?.LastError,
            tracked?.IsIgnored ?? false,
            tracked?.IgnoreNote,
            ignores,
            link?.Candidates ?? [],
            gaps,
            SeasonLines(numbered.Episodes, scoped, ignores, gaps, today),
            !gaps.IsLocalOnly && !gaps.IsComplete && OwnedEpisodeCount(show.Episodes) >= gaps.AiredEpisodes + gaps.IgnoredCount,
            tracked?.NumberingMode ?? EpisodeNumberingMode.FileNumbers,
            tracked?.SeasonTable ?? [],
            options,
            numbered.UnplacedFiles,
            sharedWith,
            tracked?.OwnerImdbId,
            link?.DataRemovedAtUtc,
            link?.Service);
    }

    /// <summary>The reference episodes of the seasons a folder answers for — all of them unless the show is split across folders.</summary>
    private static IReadOnlyList<ReferenceEpisode> Scope(Folder folder, List<Folder>? group, NumberedEpisodes numbered)
    {
        if (group is null)
        {
            return folder.Reference;
        }

        var owned = group
            .Select(f => (IReadOnlySet<int>)(ReferenceEquals(f, folder) ? numbered : f.Numbered).Episodes.Select(e => e.Season).Where(s => s > 0).ToHashSet())
            .ToList();
        var seasons = group.SelectMany(f => f.Reference).Select(e => e.Season).ToHashSet();
        var scope = SharedReferencePolicy.SplitSeasons(owned, seasons)[group.FindIndex(f => ReferenceEquals(f, folder))];
        return [.. folder.Reference.Where(e => scope.Contains(e.Season))];
    }

    private static int OwnedEpisodeCount(IReadOnlyList<OwnedEpisode> episodes) =>
        episodes.Where(e => e.Season > 0)
            .SelectMany(e => Enumerable.Range(e.FirstNumber, Math.Max(1, e.LastNumber - e.FirstNumber + 1)).Select(n => (e.Season, n)))
            .Distinct()
            .Count();

    private static List<SeasonLine> SeasonLines(
        IReadOnlyList<OwnedEpisode> ownedEpisodes, IReadOnlyList<ReferenceEpisode> reference, IReadOnlyList<GapIgnore> ignores, SeriesGaps gaps, DateOnly today)
    {
        var aired = reference.Where(e => e.AirDate is { } date && date <= today).ToList();
        var seasons = aired.Select(e => e.Season).Concat(ownedEpisodes.Select(o => o.Season)).Where(s => s > 0).Distinct().Order();
        return seasons.Select(season =>
        {
            var airedInSeason = aired.Where(e => e.Season == season).OrderBy(e => e.Number).ToList();
            var owned = ownedEpisodes.Where(o => o.Season == season)
                .SelectMany(o => Enumerable.Range(o.FirstNumber, Math.Max(1, o.LastNumber - o.FirstNumber + 1)))
                .Distinct()
                .Count();
            var wholeSeason = gaps.NewSeasons.Concat(gaps.MissingSeasons).Any(s => s.Season == season);
            var missing = wholeSeason
                ? airedInSeason.Select(e => new EpisodeGap(e.Season, e.Number, e.Name, e.AirDate)).ToList()
                : gaps.MissingEpisodes.Where(e => e.Season == season).ToList();
            var isIgnored = ignores.Any(i => i.Scope == GapIgnoreScope.Season && i.Season == season);
            return new SeasonLine(season, airedInSeason.Count, owned, missing, gaps.ProbablyInDoubleFile.Where(e => e.Season == season).ToList(), isIgnored);
        }).ToList();
    }

    /// <summary>A folder of the catalogue with its reference data and its files in reference numbering.</summary>
    /// <param name="Show">The folder's files.</param>
    /// <param name="Tracked">The tracked show.</param>
    /// <param name="Link">The tracked show's link to the answering service.</param>
    /// <param name="Reference">Cached reference episodes (empty when not linked or not checked).</param>
    /// <param name="Numbered">The files in reference numbering (the files as they are without reference data).</param>
    private sealed record Folder(OwnedShow Show, TrackedShow? Tracked, ShowLink? Link, IReadOnlyList<ReferenceEpisode> Reference, NumberedEpisodes Numbered)
    {
        public static Folder Create(OwnedShow show, TrackedShow? tracked, IReadOnlyList<ServiceId> order, Func<ServiceId, bool> splitsTwoParters)
        {
            var link = tracked?.AnsweringLink(order);
            IReadOnlyList<ReferenceEpisode> reference = link is { IsLinked: true, CheckedAtUtc: not null } ? link.Episodes : [];
            var numbered = tracked is not null && reference.Count > 0
                ? Number(tracked.NumberingMode, tracked.SeasonTable, show.Episodes, reference, splitsTwoParters(link!.Service))
                : new NumberedEpisodes(show.Episodes, 0);
            return new Folder(show, tracked, link, reference, numbered);
        }

        /// <summary>The files in the reference's numbering — following a reference that numbers the halves of a two-part episode on its own.</summary>
        public static NumberedEpisodes Number(
            EpisodeNumberingMode mode, IReadOnlyList<SeasonMapping> table, IReadOnlyList<OwnedEpisode> files, IReadOnlyList<ReferenceEpisode> reference, bool splitsTwoParters)
        {
            var numbered = EpisodeNumberingPolicy.Apply(mode, table, files, reference);
            return splitsTwoParters && mode == EpisodeNumberingMode.FileNumbers ? EpisodeNumberingPolicy.FollowSplitTwoParters(numbered, reference) : numbered;
        }
    }
}
