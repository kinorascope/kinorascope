using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Kinorascope.Application.Abstractions;
using Kinorascope.Application.OnlineServices;
using Kinorascope.Application.Analysis.Dataset;
using Kinorascope.Application.Catalog;
using Kinorascope.Application.Reports;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Collection;
using Kinorascope.Domain.Common;

namespace Kinorascope.Application.Collection;

/// <summary>Checks the films on TMDB.</summary>
/// <param name="CheckAll">Every film and series again (otherwise only the films not checked yet and the series older than 30 days).</param>
/// <param name="Limit">At most this many films (a sample run of the probe), or <see langword="null"/>.</param>
public sealed record CheckFilmSeriesCommand(bool CheckAll = false, int? Limit = null);

/// <summary>Progress of a film series check.</summary>
/// <param name="Processed">Done so far.</param>
/// <param name="Total">To do in this step.</param>
/// <param name="Current">The film or series being read, or <see langword="null"/>.</param>
/// <param name="Step">The step: films, then series.</param>
public sealed record FilmSeriesCheckProgress(int Processed, int Total, string? Current, FilmSeriesCheckStep Step);

/// <summary>A step of the film series check.</summary>
public enum FilmSeriesCheckStep
{
    /// <summary>Matching the films and reading their collection.</summary>
    Films = 0,

    /// <summary>Reading the series' films.</summary>
    Series = 1,
}

/// <summary>What a film series check did.</summary>
/// <param name="Films">Films of the movie libraries (title and year).</param>
/// <param name="Checked">Films checked.</param>
/// <param name="Matched">Films with a TMDB film now (matched or confirmed).</param>
/// <param name="NeedsConfirmation">Films waiting for the user.</param>
/// <param name="NotFound">Films TMDB does not know.</param>
/// <param name="Failed">Films whose check failed (tried again next time).</param>
/// <param name="SeriesRead">Series read in this check.</param>
/// <param name="FromServer">Films matched from the media server (Plex).</param>
/// <param name="Server">What reading the media server gave.</param>
public sealed record FilmSeriesCheckReport(
    int Films, int Checked, int Matched, int NeedsConfirmation, int NotFound, int Failed, int SeriesRead, int FromServer = 0, MediaServerReadStatus Server = MediaServerReadStatus.Off);

/// <summary>
/// The film search of the check: the title with the year (without it when nothing is found — TMDB's year filter is
/// exact), then, when nothing is certain, the title's further searches (<see cref="FilmSeriesPolicy.FurtherSearches"/>: a first part
/// without its number, the parts around <c> - </c>) until one is certain. Every hit counts for the decision.
/// </summary>
public static class FilmSearch
{
    /// <summary>Matches a film.</summary>
    /// <param name="source">TMDB.</param>
    /// <param name="title">Title from the catalogue.</param>
    /// <param name="year">Year from the catalogue.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The decision.</returns>
    public static async Task<ShowMatchDecision> MatchAsync(IFilmMetadataSource source, string title, int? year, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        var hits = (await SearchAsync(source, title, year, cancellationToken).ConfigureAwait(false)).ToList();
        var decision = FilmSeriesPolicy.Decide(title, year, hits);
        foreach (var further in FilmSeriesPolicy.FurtherSearches(title))
        {
            if (decision.State == ShowMatchState.Matched)
            {
                break;
            }

            var more = await SearchAsync(source, further, year, cancellationToken).ConfigureAwait(false);
            var added = more.Where(hit => hits.TrueForAll(known => known.ExternalId != hit.ExternalId)).ToList();
            if (added.Count > 0)
            {
                hits.AddRange(added);
                decision = FilmSeriesPolicy.Decide(title, year, hits);
            }
        }

        return decision;
    }

    private static async Task<IReadOnlyList<FilmSearchHit>> SearchAsync(IFilmMetadataSource source, string title, int? year, CancellationToken cancellationToken)
    {
        var hits = await source.SearchFilmsAsync(title, year, cancellationToken).ConfigureAwait(false);
        if (hits.Count == 0 && year is not null)
        {
            // The year filter of the search is exact; a film listed one year off is found without it.
            hits = await source.SearchFilmsAsync(title, null, cancellationToken).ConfigureAwait(false);
        }

        return hits;
    }
}

/// <summary>
/// The film series check: tracks every film of the movie libraries (title key + year), takes the films'
/// TMDB ids from the user's Plex when found (by the files' paths — the user &gt; Plex &gt; the search), matches the other due films
/// on TMDB (<see cref="FilmSearch"/>), reads each linked film's collection and then every collection that is new or older than 30 days.
/// Saves after every film, so a cancelled check keeps what it found. Runs at the TMDB adapter's pace. A background refresh of the films'
/// TMDB data gives way to it (<see cref="TmdbCheckGate"/>).
/// </summary>
/// <param name="sources">The reference databases (the first one turned on that knows film series answers).</param>
/// <param name="server">The user's media server (Plex).</param>
/// <param name="catalog">Catalogue read model (the present films).</param>
/// <param name="films">Tracked films.</param>
/// <param name="collections">Film series.</param>
/// <param name="unitOfWork">Unit of work.</param>
/// <param name="clock">Clock.</param>
/// <param name="gate">Keeps the background refresh away while the check runs.</param>
/// <param name="logger">Logger.</param>
public sealed class CheckFilmSeriesHandler(
    MetadataSources sources,
    IMediaServerLibrary server,
    ICatalogReadModel catalog,
    ITrackedFilmRepository films,
    IFilmCollectionRepository collections,
    IUnitOfWork unitOfWork,
    IClock clock,
    TmdbCheckGate gate,
    ILogger<CheckFilmSeriesHandler> logger)
{
    private readonly IFilmMetadataSource source = sources.FirstFilmSource(ServiceCapability.FilmSeries);

    /// <summary>Error code: no TMDB key.</summary>
    public const string NoKeyCode = "FilmSeries.NoKey";

    /// <summary>Error code: TMDB rejected the key.</summary>
    public const string KeyRejectedCode = "FilmSeries.KeyRejected";

    /// <summary>Checks.</summary>
    /// <param name="command">What to check.</param>
    /// <param name="progress">Progress receiver.</param>
    /// <param name="cancellationToken">Cancellation token (keeps what was found).</param>
    /// <returns>The report, or why the check could not run.</returns>
    public async Task<Result<FilmSeriesCheckReport>> HandleAsync(CheckFilmSeriesCommand command, IProgress<FilmSeriesCheckProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (MetadataSources.IsNone(source))
        {
            return Result.Failure<FilmSeriesCheckReport>(new Error(MetadataSources.NoServiceCode, "No service that knows film series is turned on — Settings → Online services."));
        }

        if (!source.IsConfigured)
        {
            return Result.Failure<FilmSeriesCheckReport>(new Error(NoKeyCode, $"No {source.Name} API key is set — enter it in Settings → Online services."));
        }

        using var lease = await gate.EnterCheckAsync(TmdbLane.Films, cancellationToken).ConfigureAwait(false);
        var owned = await FilmSeriesCatalogue.OwnedFilmsAsync(catalog, cancellationToken).ConfigureAwait(false);
        var tracked = await TrackAllAsync(owned, cancellationToken).ConfigureAwait(false);
        var (serverRead, serverIds) = await ReadServerIdsAsync(owned, cancellationToken).ConfigureAwait(false);
        await RecordServerAgreementAsync(tracked, serverIds, cancellationToken).ConfigureAwait(false);

        var service = source.Service;
        var due = tracked
            .Where(film => FilmSeriesPolicy.IsDue(film.LinkAt(service), command.CheckAll) ||
                           FilmSeriesPolicy.IsServerDue(film, service, serverIds.GetValueOrDefault(film.FilmKey)))
            .OrderBy(film => film.Title, StringComparer.OrdinalIgnoreCase)
            .ThenBy(film => film.Year)
            .ToList();
        if (command.Limit is { } limit)
        {
            due = [.. due.Take(limit)];
        }

        logger.LogInformation("Film series check started: {Due} of {Films} films due (check all: {CheckAll})", due.Count, tracked.Count, command.CheckAll);
        int processed = 0, failed = 0;
        foreach (var film in due)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new FilmSeriesCheckProgress(processed, due.Count, Display(film), FilmSeriesCheckStep.Films));
            try
            {
                await CheckOneAsync(film, serverIds.GetValueOrDefault(film.FilmKey), cancellationToken).ConfigureAwait(false);
            }
            catch (MetadataSourceException ex) when (ex.Kind == MetadataFailureKind.Unauthorized)
            {
                logger.LogWarning("Film series check stopped: {Source} rejected the API key ({Message})", source.Name, ex.Message);
                return Result.Failure<FilmSeriesCheckReport>(new Error(KeyRejectedCode, $"{source.Name} rejected the API key: {ex.Message}"));
            }
            catch (MetadataSourceException ex)
            {
                failed++;
                film.RecordCheckFailure(service, ex.Message, clock.UtcNow);
                logger.LogWarning("Check of {Film} failed: {Kind} {Message}", Display(film), ex.Kind, ex.Message);
            }

            await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            processed++;
        }

        var read = await ReadSeriesAsync(tracked, command.CheckAll, progress, cancellationToken).ConfigureAwait(false);
        if (read.Failure is { } failure)
        {
            return Result.Failure<FilmSeriesCheckReport>(failure);
        }

        var report = new FilmSeriesCheckReport(
            tracked.Count,
            processed,
            tracked.Count(film => film.LinkAt(service)?.IsLinked == true),
            tracked.Count(film => film.LinkAt(service)?.State == ShowMatchState.NeedsConfirmation),
            tracked.Count(film => film.LinkAt(service)?.State == ShowMatchState.NotFound),
            failed,
            read.Count,
            tracked.Count(film => film.LinkAt(service) is { IsLinked: true, Source: LinkSource.MediaServer }),
            serverRead.Status);
        logger.LogInformation(
            "Film series check finished: {Checked} films checked, {Matched} matched ({FromServer} from {Server}), {NeedsConfirmation} to confirm, {NotFound} not found, {Failed} failed, {Series} series read",
            report.Checked, report.Matched, report.FromServer, server.Name, report.NeedsConfirmation, report.NotFound, report.Failed, report.SeriesRead);
        return Result.Success(report);
    }

    private async Task<List<TrackedFilm>> TrackAllAsync(IReadOnlyList<OwnedFilm> owned, CancellationToken cancellationToken)
    {
        var all = (await films.GetAllAsync(cancellationToken).ConfigureAwait(false)).ToDictionary(film => film.FilmKey, StringComparer.Ordinal);
        var inCatalogue = new List<TrackedFilm>();
        foreach (var film in owned)
        {
            if (!all.TryGetValue(film.Key, out var tracked))
            {
                tracked = TrackedFilm.Track(film.Title, film.Year, clock.UtcNow);
                films.Add(tracked);
                all.Add(film.Key, tracked);
            }

            inCatalogue.Add(tracked);
        }

        await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return inCatalogue;
    }

    /// <summary>Reads the media server and gives every owned film its id there (all known copies agree).</summary>
    private async Task<(MediaServerRead Read, Dictionary<string, ServerFilmId> Ids)> ReadServerIdsAsync(IReadOnlyList<OwnedFilm> owned, CancellationToken cancellationToken)
    {
        var read = await server.ReadFilmsAsync(cancellationToken).ConfigureAwait(false);
        var ids = new Dictionary<string, ServerFilmId>(StringComparer.Ordinal);
        if (read.Status != MediaServerReadStatus.Read)
        {
            logger.LogInformation("{Server} ids not used: {Status} {Location} {Message}", server.Name, read.Status, read.Location ?? "-", read.Message ?? string.Empty);
            return (read, ids);
        }

        var byPath = new Dictionary<string, MediaServerFilm>(StringComparer.OrdinalIgnoreCase);
        foreach (var film in read.Films)
        {
            byPath.TryAdd(FilmSeriesCatalogue.PathKey(film.FilePath), film);
        }

        foreach (var film in owned)
        {
            if (FilmSeriesPolicy.ServerId(film.Files.Select(FilmSeriesCatalogue.PathKey), byPath) is { } id)
            {
                ids[film.Key] = id;
            }
        }

        logger.LogInformation("{Server} read from {Location}: {Files} film files ({WithTmdb} with a TMDB id); {Known} of {Films} films have an id there",
            server.Name, read.Location, read.Films.Count, read.WithTmdbId, ids.Count, owned.Count);
        return (read, ids);
    }

    /// <summary>A film the search matched to the server's film only records the source (no call).</summary>
    private async Task RecordServerAgreementAsync(IReadOnlyList<TrackedFilm> tracked, IReadOnlyDictionary<string, ServerFilmId> serverIds, CancellationToken cancellationToken)
    {
        var recorded = 0;
        var service = source.Service;
        foreach (var film in tracked)
        {
            if (serverIds.TryGetValue(film.FilmKey, out var id) && id.TmdbId is { } tmdb && film.LinkAt(service) is { IsLinked: true } link &&
                link.NumericId() == tmdb && FilmSeriesPolicy.IsServerDue(film, service, id) && film.ApplyServerMatch(service, tmdb, null, id.Key, clock.UtcNow))
            {
                recorded++;
            }
        }

        if (recorded > 0)
        {
            await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            logger.LogInformation("{Server} confirms the search's film for {Recorded} films", server.Name, recorded);
        }
    }

    private async Task CheckOneAsync(TrackedFilm film, ServerFilmId? serverId, CancellationToken cancellationToken)
    {
        var service = source.Service;
        if (serverId is not null && film.LinkAt(service)?.IsOwnerDecision != true)
        {
            var id = serverId.TmdbId ?? (serverId.ImdbId is { } imdb ? (await source.FindFilmByImdbIdAsync(imdb, cancellationToken).ConfigureAwait(false))?.ExternalId : null);
            if (id is { } tmdb)
            {
                try
                {
                    var previous = film.LinkAt(service)?.Name;
                    var reference = await source.GetFilmAsync(tmdb, cancellationToken).ConfigureAwait(false);
                    film.ApplyServerMatch(service, tmdb, reference.Title, serverId.Key, clock.UtcNow);
                    film.ApplyDetails(service, reference, clock.UtcNow);
                    logger.LogDebug("Match of {Film} from {Server}: {Title} (was {Previous})", Display(film), server.Name, reference.Title, previous ?? "-");
                    return;
                }
                catch (MetadataSourceException ex) when (ex.Kind == MetadataFailureKind.NotFound)
                {
                    // Plex keeps ids TMDB has since removed: the search decides instead.
                    logger.LogInformation("{Server}'s film {Id} of {Film} is not on {Source} any more — searched instead", server.Name, tmdb, Display(film), source.Name);
                }
            }
            else
            {
                logger.LogInformation("{Server}'s {Id} of {Film} is not on {Source} — searched instead", server.Name, serverId.Key, Display(film), source.Name);
            }

            film.NoteServerIdTried(serverId.Key, clock.UtcNow);
        }

        var current = film.LinkAt(service);
        var state = current?.State ?? ShowMatchState.Unchecked;
        if (state is ShowMatchState.Unchecked or ShowMatchState.NotFound ||
            (state == ShowMatchState.NeedsConfirmation && current?.IsOwnerDecision != true))
        {
            var decision = await FilmSearch.MatchAsync(source, film.Title, film.Year, cancellationToken).ConfigureAwait(false);
            film.ApplyAutomaticMatch(service, decision, clock.UtcNow);
            logger.LogDebug("Match of {Film}: {State} {Title} (similarity {Similarity}, {Candidates} candidates)",
                Display(film), decision.State, decision.Match?.Name, decision.Match?.Similarity, decision.Candidates.Count);
        }

        if (film.LinkAt(service) is { IsLinked: true } linked && linked.NumericId() is { } linkedId)
        {
            var reference = await source.GetFilmAsync(linkedId, cancellationToken).ConfigureAwait(false);
            film.ApplyDetails(service, reference, clock.UtcNow);
        }
    }

    private async Task<(int Count, Error? Failure)> ReadSeriesAsync(
        IReadOnlyList<TrackedFilm> tracked, bool checkAll, IProgress<FilmSeriesCheckProgress>? progress, CancellationToken cancellationToken)
    {
        var service = source.Service;
        var known = (await collections.GetAllAsync(cancellationToken).ConfigureAwait(false))
            .Where(collection => collection.Service == service)
            .ToDictionary(collection => collection.ExternalId, StringComparer.Ordinal);
        var now = clock.UtcNow;
        var due = tracked
            .Select(film => film.LinkAt(service))
            .Where(link => link is { IsLinked: true, SeriesId: not null })
            .GroupBy(link => link!.SeriesId!, StringComparer.Ordinal)
            .Where(group => !known.TryGetValue(group.Key, out var collection) || FilmSeriesPolicy.IsStale(collection, checkAll, now))
            .Select(group => (Id: group.Key, Name: group.First()!.SeriesName ?? group.Key))
            .OrderBy(series => series.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var count = 0;
        foreach (var (id, name) in due)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new FilmSeriesCheckProgress(count, due.Count, name, FilmSeriesCheckStep.Series));
            try
            {
                var reference = await source.GetCollectionAsync(int.Parse(id, System.Globalization.CultureInfo.InvariantCulture), cancellationToken).ConfigureAwait(false);
                if (known.TryGetValue(id, out var collection))
                {
                    collection.Apply(reference, clock.UtcNow);
                }
                else
                {
                    collection = FilmCollection.Read(service, reference, clock.UtcNow);
                    collections.Add(collection);
                    known.Add(id, collection);
                }

                await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                count++;
            }
            catch (MetadataSourceException ex) when (ex.Kind == MetadataFailureKind.Unauthorized)
            {
                return (count, new Error(KeyRejectedCode, $"{source.Name} rejected the API key: {ex.Message}"));
            }
            catch (MetadataSourceException ex)
            {
                logger.LogWarning("Series {Series} could not be read: {Kind} {Message}", name, ex.Kind, ex.Message);
            }
        }

        progress?.Report(new FilmSeriesCheckProgress(count, due.Count, null, FilmSeriesCheckStep.Series));
        return (count, null);
    }

    private static string Display(TrackedFilm film) => film.Year is { } year ? $"{film.Title} ({year})" : film.Title;
}

/// <summary>A film of the movie libraries (title and year, whatever library) with the libraries and files holding it.</summary>
/// <param name="Key">The film key (<see cref="FilmSeriesPolicy.Key"/>).</param>
/// <param name="Title">Title as the catalogue has it.</param>
/// <param name="Year">Year.</param>
/// <param name="Libraries">The libraries holding it.</param>
/// <param name="Files">The absolute paths of its files (every copy — the media server's ids are found by them).</param>
public sealed record OwnedFilm(string Key, string Title, int? Year, IReadOnlyList<string> Libraries, IReadOnlyList<string> Files);

/// <summary>The present films of the movie libraries, one per title and year.</summary>
public static class FilmSeriesCatalogue
{
    /// <summary>Loads the owned films.</summary>
    /// <param name="catalog">Catalogue read model.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The films, by key.</returns>
    public static async Task<IReadOnlyList<OwnedFilm>> OwnedFilmsAsync(ICatalogReadModel catalog, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        var items = await catalog.GetDuplicateCandidatesAsync(cancellationToken).ConfigureAwait(false);
        return [.. items
            .Where(item => item.Kind == MediaItemKind.Movie)
            .GroupBy(item => FilmSeriesPolicy.Key(item.Title, item.Year), StringComparer.Ordinal)
            .Select(group => new OwnedFilm(group.Key, group.First().Title, group.First().Year,
                [.. group.Select(item => item.LibraryName).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
                [.. group.SelectMany(item => item.Files)]))];
    }

    /// <summary>Returns a file path as it is compared with the media server's (backslashes, no surrounding blanks; case is ignored).</summary>
    /// <param name="path">The path.</param>
    /// <returns>The key.</returns>
    public static string PathKey(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return path.Trim().Replace('/', '\\');
    }
}

/// <summary>A film whose TMDB match waits for the user (to confirm or not found).</summary>
/// <param name="FilmKey">The film key.</param>
/// <param name="Title">Title as the catalogue has it.</param>
/// <param name="Year">Year.</param>
/// <param name="State">To confirm or not found.</param>
/// <param name="Candidates">The service's candidates.</param>
/// <param name="Libraries">The libraries holding it.</param>
public sealed record UnresolvedFilm(string FilmKey, string Title, int? Year, ShowMatchState State, IReadOnlyList<LinkCandidate> Candidates, IReadOnlyList<string> Libraries);

/// <summary>One of the user's films as <i>I have it…</i> offers it.</summary>
/// <param name="FilmKey">The film key.</param>
/// <param name="Title">Title as the catalogue has it.</param>
/// <param name="Year">Year.</param>
/// <param name="Libraries">The libraries holding it.</param>
/// <param name="State">Its match state.</param>
/// <param name="ExternalTitle">The TMDB film it is matched to, when linked.</param>
/// <param name="Source">Where the match came from.</param>
public sealed record FilmChoice(string FilmKey, string Title, int? Year, IReadOnlyList<string> Libraries, ShowMatchState State, string? ExternalTitle, LinkSource Source);

/// <summary>Orders the user's films for <i>I have it…</i>: the nearest title and year first.</summary>
public static class FilmChoices
{
    /// <summary>How many films the list shows.</summary>
    public const int Shown = 12;

    /// <summary>Ranks the films for a film of a series.</summary>
    /// <param name="films">The user's films.</param>
    /// <param name="title">The series film's title.</param>
    /// <param name="year">Its year.</param>
    /// <param name="query">The user's search text (every word must be in the title), or blank.</param>
    /// <param name="take">How many.</param>
    /// <returns>The films, the most alike first (an equal title, then the nearest year, then the films without a match).</returns>
    public static IReadOnlyList<FilmChoice> Rank(IReadOnlyList<FilmChoice> films, string title, int? year, string? query, int take = Shown)
    {
        ArgumentNullException.ThrowIfNull(films);
        var words = ShowMatchPolicy.Normalize(query).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var text = words.Length > 0 ? query! : title;
        return [.. films
            .Where(film => words.Length == 0 || ShowMatchPolicy.Normalize(film.Title) is var key && words.All(word => key.Contains(word, StringComparison.Ordinal)))
            .Select(film => (Film: film, Similarity: FilmSeriesPolicy.TitleSimilarity(film.Title, text),
                Distance: year is { } y && film.Year is { } fy ? Math.Abs(fy - y) : 99))
            .OrderByDescending(x => x.Similarity)
            .ThenBy(x => x.Distance)
            .ThenBy(x => x.Film.State is ShowMatchState.Matched or ShowMatchState.Confirmed ? 1 : 0)
            .ThenBy(x => x.Film.Title, StringComparer.OrdinalIgnoreCase)
            .Take(take)
            .Select(x => x.Film)];
    }
}

/// <summary>Counts of the film series page.</summary>
/// <param name="Films">Films of the movie libraries.</param>
/// <param name="Checked">Films checked on TMDB.</param>
/// <param name="Matched">Films with a TMDB film.</param>
/// <param name="ToConfirm">Films waiting for the user.</param>
/// <param name="NotFound">Films TMDB does not know.</param>
/// <param name="InSeries">Films that belong to a series.</param>
/// <param name="Series">Series with at least one owned film.</param>
/// <param name="SeriesWithGaps">Series with missing films.</param>
/// <param name="MissingFilms">Missing films.</param>
/// <param name="UpcomingFilms">Films not released yet.</param>
/// <param name="FromServer">Films matched from the media server (Plex).</param>
/// <param name="FilmsToCheckAgain">Films whose TMDB data was removed (too old, not refreshed) — they need a new check.</param>
/// <param name="SeriesToCheckAgain">Series of the user's films whose TMDB data was removed — read again at the next check.</param>
public sealed record FilmSeriesSummary(int Films, int Checked, int Matched, int ToConfirm, int NotFound, int InSeries, int Series, int SeriesWithGaps, int MissingFilms, int UpcomingFilms, int FromServer = 0,
    int FilmsToCheckAgain = 0, int SeriesToCheckAgain = 0);

/// <summary>The film series page.</summary>
/// <param name="Series">Every series with an owned film, the ones with gaps first.</param>
/// <param name="Unresolved">Films waiting for the user.</param>
/// <param name="Summary">The counts.</param>
/// <param name="SourceConfigured">Whether the user's TMDB key is set.</param>
/// <param name="Films">Every film of the movie libraries with its match (<i>I have it…</i>), by title.</param>
public sealed record FilmSeriesOverview(IReadOnlyList<FilmSeriesLine> Series, IReadOnlyList<UnresolvedFilm> Unresolved, FilmSeriesSummary Summary, bool SourceConfigured,
    IReadOnlyList<FilmChoice>? Films = null);

/// <summary>Computes the film series page live from the catalogue, the tracked films and the stored series.</summary>
/// <param name="catalog">Catalogue read model.</param>
/// <param name="films">Tracked films.</param>
/// <param name="collections">Film series.</param>
/// <param name="sources">The reference databases (the first one turned on that knows film series: its links and whether its key is set).</param>
/// <param name="clock">Clock.</param>
public sealed class GetFilmSeriesHandler(ICatalogReadModel catalog, ITrackedFilmRepository films, IFilmCollectionRepository collections, MetadataSources sources, IClock clock)
{
    private readonly IFilmMetadataSource source = sources.FirstFilmSource(ServiceCapability.FilmSeries);

    /// <summary>Computes.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The overview.</returns>
    public async Task<FilmSeriesOverview> HandleAsync(CancellationToken cancellationToken)
    {
        var owned = (await FilmSeriesCatalogue.OwnedFilmsAsync(catalog, cancellationToken).ConfigureAwait(false)).ToDictionary(film => film.Key, StringComparer.Ordinal);
        var service = source.Service;
        var tracked = (await films.GetAllAsync(cancellationToken).ConfigureAwait(false)).Where(film => owned.ContainsKey(film.FilmKey)).ToList();
        var links = tracked.ToDictionary(film => film, film => film.LinkAt(service));
        var ownedById = new Dictionary<string, IReadOnlyList<OwnedPartFilm>>(StringComparer.Ordinal);
        foreach (var film in tracked.Where(film => links[film]?.IsLinked == true).OrderBy(film => film.Title, StringComparer.OrdinalIgnoreCase))
        {
            var mine = owned[film.FilmKey];
            var link = links[film]!;
            var part = new OwnedPartFilm(film.FilmKey, mine.Title, mine.Year, mine.Libraries, link.Source);
            ownedById[link.ExternalId!] = ownedById.TryGetValue(link.ExternalId!, out var more) ? [.. more, part] : [part];
        }

        var today = DateOnly.FromDateTime(clock.UtcNow);
        var allCollections = (await collections.GetAllAsync(cancellationToken).ConfigureAwait(false)).Where(collection => collection.Service == service).ToList();
        var ownedCollections = links.Values.Where(link => link is { IsLinked: true, SeriesId: not null }).Select(link => link!.SeriesId!).ToHashSet(StringComparer.Ordinal);
        var lines = allCollections
            .Select(collection => FilmSeriesPolicy.Evaluate(collection, ownedById, today))
            .Where(line => line.Owned > 0)
            .OrderByDescending(line => line.HasGaps)
            .ThenBy(line => line.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        // The films marked "not on TMDB" stay at the end of the list, so a wrong choice can be searched again.
        var unresolved = tracked
            .Where(film => links[film]?.State is ShowMatchState.NeedsConfirmation or ShowMatchState.NotFound or ShowMatchState.NotListed)
            .OrderBy(film => links[film]!.State switch { ShowMatchState.NeedsConfirmation => 0, ShowMatchState.NotFound => 1, _ => 2 })
            .ThenBy(film => film.Title, StringComparer.OrdinalIgnoreCase)
            .Select(film => new UnresolvedFilm(film.FilmKey, film.Title, film.Year, links[film]!.State, links[film]!.Candidates, owned[film.FilmKey].Libraries))
            .ToList();
        var summary = new FilmSeriesSummary(
            owned.Count,
            tracked.Count(film => (links[film]?.State ?? ShowMatchState.Unchecked) != ShowMatchState.Unchecked),
            tracked.Count(film => links[film]?.IsLinked == true),
            tracked.Count(film => links[film]?.State == ShowMatchState.NeedsConfirmation),
            tracked.Count(film => links[film]?.State == ShowMatchState.NotFound),
            tracked.Count(film => links[film] is { IsLinked: true, SeriesId: not null }),
            lines.Count(line => !line.IsIgnored),
            lines.Count(line => line.HasGaps),
            lines.Where(line => !line.IsIgnored).Sum(line => line.Missing),
            lines.Where(line => !line.IsIgnored).Sum(line => line.Upcoming),
            tracked.Count(film => links[film] is { IsLinked: true, Source: LinkSource.MediaServer }),
            tracked.Count(film => links[film]?.DataRemovedAtUtc is not null),
            allCollections.Count(collection => collection.DataRemovedAtUtc is not null && ownedCollections.Contains(collection.ExternalId)));
        var byKey = tracked.ToDictionary(film => film.FilmKey, StringComparer.Ordinal);
        var choices = owned.Values
            .Select(film => byKey.TryGetValue(film.Key, out var match) && links[match] is { } link
                ? new FilmChoice(film.Key, film.Title, film.Year, film.Libraries, link.State, link.IsLinked ? link.Name : null, link.Source)
                : new FilmChoice(film.Key, film.Title, film.Year, film.Libraries, ShowMatchState.Unchecked, null, LinkSource.Search))
            .OrderBy(film => film.Title, StringComparer.OrdinalIgnoreCase)
            .ThenBy(film => film.Year)
            .ToList();
        return new FilmSeriesOverview(lines, unresolved, summary, source.IsConfigured, choices);
    }
}

/// <summary>The user's choice for a film's TMDB match.</summary>
public enum FilmMatchChoice
{
    /// <summary>One of the candidates.</summary>
    Confirm = 0,

    /// <summary>A pasted TMDB or IMDb link (or a TMDB id).</summary>
    UseLink = 1,

    /// <summary>The film is not on TMDB.</summary>
    NotListed = 2,

    /// <summary>Forget the match: the next check searches again.</summary>
    Reset = 3,

    /// <summary><i>Not this film</i>: the match is removed and the film waits for the user.</summary>
    Reject = 4,
}

/// <summary>The user decides a film's TMDB match.</summary>
/// <param name="FilmKey">The film key.</param>
/// <param name="Choice">The choice.</param>
/// <param name="ExternalId">The candidate's id at the service (Confirm).</param>
/// <param name="Link">The pasted link (UseLink).</param>
public sealed record DecideFilmMatchCommand(string FilmKey, FilmMatchChoice Choice, string? ExternalId = null, string? Link = null);

/// <summary>
/// Applies the user's decision: a confirmed or linked film is read at once (its collection, and the collection's films when new),
/// so the series appears without another check. Logged — the user's own decision. A background refresh of the films' TMDB data stops
/// first, so it never writes over the decision (<see cref="TmdbCheckGate.PauseBackgroundAsync"/>).
/// </summary>
/// <param name="sources">The reference databases (the first one turned on that knows film series).</param>
/// <param name="films">Tracked films.</param>
/// <param name="collections">Film series.</param>
/// <param name="unitOfWork">Unit of work.</param>
/// <param name="clock">Clock.</param>
/// <param name="gate">Stops a background refresh of the films first.</param>
/// <param name="logger">Logger.</param>
public sealed class DecideFilmMatchHandler(
    MetadataSources sources, ITrackedFilmRepository films, IFilmCollectionRepository collections, IUnitOfWork unitOfWork, IClock clock, TmdbCheckGate gate,
    ILogger<DecideFilmMatchHandler> logger)
{
    private readonly IFilmMetadataSource source = sources.FirstFilmSource(ServiceCapability.FilmSeries);

    /// <summary>Decides.</summary>
    /// <param name="command">The decision.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Success, or why not.</returns>
    public async Task<Result> HandleAsync(DecideFilmMatchCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await gate.PauseBackgroundAsync(TmdbLane.Films, cancellationToken).ConfigureAwait(false);
        var film = (await films.GetAllAsync(cancellationToken).ConfigureAwait(false)).FirstOrDefault(f => string.Equals(f.FilmKey, command.FilmKey, StringComparison.Ordinal));
        if (film is null)
        {
            return Result.Failure(new Error("FilmSeries.UnknownFilm", "The film is not tracked — run Check films first."));
        }

        var service = source.Service;
        switch (command.Choice)
        {
            case FilmMatchChoice.NotListed:
                film.MarkNotListed(service, clock.UtcNow);
                break;
            case FilmMatchChoice.Reset:
                film.ResetMatch(service, clock.UtcNow);
                break;
            case FilmMatchChoice.Reject:
                logger.LogInformation("User: {Film} ({Year}) is not {Title}", film.Title, film.Year, film.LinkAt(service)?.Name ?? "-");
                film.Reject(service, clock.UtcNow);
                break;
            default:
                int? id = int.TryParse(command.ExternalId, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var chosen) ? chosen : null;
                try
                {
                    if (command.Choice == FilmMatchChoice.UseLink)
                    {
                        var link = PastedFilmLink.TryParse(command.Link);
                        if (link is null)
                        {
                            return Result.Failure(new Error("FilmSeries.InvalidLink",
                                $"Paste a {source.Name} or IMDb link of the film, e.g. https://www.themoviedb.org/movie/12345 or https://www.imdb.com/title/tt1234567/."));
                        }

                        id = link.ExternalId ?? (await source.FindFilmByImdbIdAsync(link.ImdbId!, cancellationToken).ConfigureAwait(false))?.ExternalId;
                        if (id is null)
                        {
                            return Result.Failure(new Error("FilmSeries.NotFound", $"{source.Name} has no film for {link.ImdbId}."));
                        }
                    }

                    if (id is not > 0)
                    {
                        return Result.Failure(new Error("FilmSeries.NoChoice", "Choose a candidate or paste a link."));
                    }

                    var reference = await source.GetFilmAsync(id.Value, cancellationToken).ConfigureAwait(false);
                    film.Confirm(service, id.Value, reference.Title, clock.UtcNow);
                    film.ApplyDetails(service, reference, clock.UtcNow);
                    if (reference.CollectionId is { } collectionId &&
                        !(await collections.GetAllAsync(cancellationToken).ConfigureAwait(false))
                            .Any(c => c.Service == service && c.ExternalId == collectionId.ToString(System.Globalization.CultureInfo.InvariantCulture)))
                    {
                        collections.Add(FilmCollection.Read(service, await source.GetCollectionAsync(collectionId, cancellationToken).ConfigureAwait(false), clock.UtcNow));
                    }
                }
                catch (MetadataSourceException ex)
                {
                    return Result.Failure(new Error("FilmSeries.SourceFailed", ex.Message));
                }

                break;
        }

        await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        var decided = film.LinkAt(service);
        logger.LogInformation("User decision for the film {Film} ({Year}) at {Service}: {Choice} → {State} {Title}, series {Series}",
            film.Title, film.Year, service, command.Choice, decided?.State, decided?.Name, decided?.SeriesName ?? "-");
        return Result.Success();
    }
}

/// <summary>The user ignores a series or one film of it, or shows it again.</summary>
/// <param name="Service">The series' service.</param>
/// <param name="CollectionId">The series' id at its service.</param>
/// <param name="Ignore">Ignore or show again.</param>
/// <param name="PartId">One film of the series (its id at the service), or <see langword="null"/> for the whole series.</param>
public sealed record SetFilmSeriesIgnoreCommand(ServiceId Service, string CollectionId, bool Ignore, string? PartId = null);

/// <summary>Stores the user's ignore of a series or a film of it (logged).</summary>
/// <param name="collections">Film series.</param>
/// <param name="unitOfWork">Unit of work.</param>
/// <param name="logger">Logger.</param>
public sealed class SetFilmSeriesIgnoreHandler(IFilmCollectionRepository collections, IUnitOfWork unitOfWork, ILogger<SetFilmSeriesIgnoreHandler> logger)
{
    /// <summary>Applies.</summary>
    /// <param name="command">The ignore.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Success, or why not.</returns>
    public async Task<Result> HandleAsync(SetFilmSeriesIgnoreCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var collection = (await collections.GetAllAsync(cancellationToken).ConfigureAwait(false))
            .FirstOrDefault(c => c.Service == command.Service && c.ExternalId == command.CollectionId);
        if (collection is null)
        {
            return Result.Failure(new Error("FilmSeries.UnknownSeries", "The series is not known — run Check films first."));
        }

        if (command.PartId is { } part)
        {
            collection.SetPartIgnored(part, command.Ignore);
        }
        else
        {
            collection.SetIgnored(command.Ignore);
        }

        await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        logger.LogInformation("User {Action} {What} of the series {Series}", command.Ignore ? "ignores" : "shows again",
            command.PartId is { } id ? $"the film {collection.Parts.FirstOrDefault(p => p.Id == id)?.Title ?? id}" : "all films",
            collection.Name);
        return Result.Success();
    }
}

/// <summary>Writes the film series as CSV: one line per film of every series.</summary>
/// <param name="overview">The overview.</param>
/// <param name="writer">Export folder writer.</param>
/// <param name="clock">Clock.</param>
/// <param name="logger">Logger.</param>
public sealed class ExportFilmSeriesCsvHandler(GetFilmSeriesHandler overview, IExportWriter writer, IClock clock, ILogger<ExportFilmSeriesCsvHandler> logger)
{
    /// <summary>File name of the export.</summary>
    public const string FileName = "film-series.csv";

    /// <summary>Writes the export.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <param name="format">CSV format.</param>
    /// <returns>The export result.</returns>
    public async Task<ExportResult> HandleAsync(CancellationToken cancellationToken, CsvFormat? format = null)
    {
        format ??= CsvFormat.Invariant;
        var stopwatch = Stopwatch.StartNew();
        var view = await overview.HandleAsync(cancellationToken).ConfigureAwait(false);
        var folder = writer.CreateFolder($"film-series-{clock.UtcNow.ToLocalTime():yyyyMMdd-HHmmss}");
        var rows = 0;
        using (var csv = folder.CreateText(FileName, byteOrderMark: true))
        {
            await csv.WriteLineAsync(Csv.Line(format, "series", "series_ignored", "film", "release_date", "state", "libraries", "service", "service_id")).ConfigureAwait(false);
            foreach (var line in view.Series)
            {
                foreach (var part in line.Parts)
                {
                    await csv.WriteLineAsync(Csv.Line(format, line.Name, line.IsIgnored, part.Part.Title, part.Part.ReleaseDate?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                        part.State, string.Join(" | ", part.Libraries), line.Service, part.Part.Id)).ConfigureAwait(false);
                    rows++;
                }
            }
        }

        logger.LogInformation("Exported {Rows} films of {Series} film series to {Folder}", rows, view.Series.Count, folder.AbsolutePath);
        return new ExportResult(folder.AbsolutePath, Path.Combine(folder.AbsolutePath, FileName), rows, stopwatch.Elapsed);
    }
}
