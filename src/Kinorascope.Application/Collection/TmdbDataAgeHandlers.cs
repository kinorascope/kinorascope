using System.Globalization;
using Microsoft.Extensions.Logging;
using Kinorascope.Application.Abstractions;
using Kinorascope.Application.Catalog;
using Kinorascope.Domain.Collection;
using Kinorascope.Domain.Common;

namespace Kinorascope.Application.Collection;

/// <summary>Why a background refresh of TMDB data ended before the last entry.</summary>
public enum TmdbRefreshStop
{
    /// <summary>It did not stop: every due entry was tried.</summary>
    None = 0,

    /// <summary>No TMDB key is set: nothing could be read.</summary>
    NoKey = 1,

    /// <summary>TMDB rejected the key.</summary>
    KeyRejected = 2,

    /// <summary>TMDB could not be reached (<see cref="TmdbRefresh.UnreachableAfter"/> failures in a row).</summary>
    Unreachable = 3,

    /// <summary>TMDB is turned off (Settings → Online services): nothing is read; what is due is removed as without a key.</summary>
    TurnedOff = 4,
}

/// <summary>What a background refresh of TMDB data did.</summary>
/// <param name="Due">Entries whose TMDB data is six months old (or older).</param>
/// <param name="Refreshed">Entries read again.</param>
/// <param name="Failed">Entries whose refresh failed (tried again at the next run; removed after the grace).</param>
/// <param name="Stop">Why it ended early.</param>
public sealed record TmdbRefreshReport(int Due, int Refreshed, int Failed, TmdbRefreshStop Stop = TmdbRefreshStop.None)
{
    /// <summary>Gets the report of a refresh with nothing due.</summary>
    public static TmdbRefreshReport Nothing { get; } = new(0, 0, 0);
}

/// <summary>Shared rules of the background refreshes.</summary>
public static class TmdbRefresh
{
    /// <summary>Failures of TMDB itself in a row (network, server, unreadable answers) after which a refresh stops for this run.</summary>
    public const int UnreachableAfter = 3;

    /// <summary>Returns whether a failure says TMDB itself is unavailable (not a missing entry).</summary>
    /// <param name="kind">The failure.</param>
    /// <returns><see langword="true"/> for network, server and answer failures.</returns>
    public static bool IsUnavailable(MetadataFailureKind kind) => kind is MetadataFailureKind.Unavailable or MetadataFailureKind.InvalidResponse;
}

/// <summary>
/// Refreshes the TMDB data of the shows of the series libraries that is six months old (<see cref="TmdbDataAgePolicy"/>, TMDB's terms):
/// a linked show is read again (status, dates, episodes), a show waiting for the user's confirmation is searched again. Oldest first,
/// every show saved at once, through the same paced TMDB adapter as the checks. A failure is recorded on the show (its data stays until
/// the grace ends); a rejected key or TMDB out of reach stops the run. User decisions are never changed. Without a key nothing is read.
/// Runs in the background under <see cref="TmdbCheckGate"/>; cancelling keeps what was saved.
/// </summary>
/// <param name="sources">The reference databases (TMDB while it is turned on).</param>
/// <param name="owned">The shows of the catalogue (only present shows are refreshed).</param>
/// <param name="shows">Tracked shows.</param>
/// <param name="unitOfWork">Unit of work.</param>
/// <param name="clock">Clock.</param>
/// <param name="logger">Logger.</param>
public sealed class RefreshShowTmdbDataHandler(
    MetadataSources sources, IOwnedEpisodeReadModel owned, ITrackedShowRepository shows, IUnitOfWork unitOfWork, IClock clock, ILogger<RefreshShowTmdbDataHandler> logger)
{
    private readonly ISeriesMetadataSource source = sources.ShowSourceIfOn(ServiceId.Tmdb);

    /// <summary>Refreshes what is due.</summary>
    /// <param name="cancellationToken">Cancellation token (a check or a decision of the page, or the app's exit).</param>
    /// <returns>The report.</returns>
    public async Task<TmdbRefreshReport> HandleAsync(CancellationToken cancellationToken)
    {
        var now = clock.UtcNow;
        var present = (await owned.GetOwnedShowsAsync(cancellationToken).ConfigureAwait(false)).Select(show => show.Key).ToList();
        var due = (await shows.GetAllAsync(cancellationToken).ConfigureAwait(false))
            .Where(show => present.Exists(key => key.Matches(show)))
            .Where(show => TmdbDataAgePolicy.IsRefreshDue(TmdbDataAgePolicy.Evaluate(show.LinkAt(ServiceId.Tmdb), now)) &&
                           TmdbDataAgePolicy.RefreshWay(show.LinkAt(ServiceId.Tmdb)) != TmdbRefreshWay.None)
            .OrderBy(show => show.LinkAt(ServiceId.Tmdb)!.DataObtainedAtUtc)
            .ToList();
        if (due.Count == 0)
        {
            logger.LogDebug("TMDB data of the series: nothing six months old");
            return TmdbRefreshReport.Nothing;
        }

        if (MetadataSources.IsNone(source))
        {
            logger.LogInformation("TMDB data of {Due} shows is six months old but TMDB is turned off — not refreshed (removed {Grace} days after six months)",
                due.Count, TmdbDataAgePolicy.RemovalGrace.TotalDays);
            return new TmdbRefreshReport(due.Count, 0, 0, TmdbRefreshStop.TurnedOff);
        }

        if (!source.IsConfigured)
        {
            logger.LogInformation("TMDB data of {Due} shows is six months old but no {Source} key is set — not refreshed (removed {Grace} days after six months)",
                due.Count, source.Name, TmdbDataAgePolicy.RemovalGrace.TotalDays);
            return new TmdbRefreshReport(due.Count, 0, 0, TmdbRefreshStop.NoKey);
        }

        logger.LogInformation("Refreshing the TMDB data of {Due} shows (six months old)", due.Count);
        int refreshed = 0, failed = 0, unavailable = 0;
        foreach (var show in due)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await RefreshOneAsync(show, cancellationToken).ConfigureAwait(false);
                refreshed++;
                unavailable = 0;
            }
            catch (MetadataSourceException ex) when (ex.Kind == MetadataFailureKind.Unauthorized)
            {
                logger.LogWarning("The refresh of the series' TMDB data stopped: {Source} rejected the key ({Message})", source.Name, ex.Message);
                return new TmdbRefreshReport(due.Count, refreshed, failed, TmdbRefreshStop.KeyRejected);
            }
            catch (MetadataSourceException ex)
            {
                failed++;
                show.RecordCheckFailure(ServiceId.Tmdb, ex.Message, clock.UtcNow);
                logger.LogWarning("The TMDB data of {Show} could not be refreshed: {Kind} {Message} — tried again until {RemovalDue:yyyy-MM-dd}, then removed",
                    Display(show), ex.Kind, ex.Message, show.LinkAt(ServiceId.Tmdb)?.DataObtainedAtUtc is { } obtained ? TmdbDataAgePolicy.RemovalDueAtUtc(obtained) : now);
                unavailable = TmdbRefresh.IsUnavailable(ex.Kind) ? unavailable + 1 : 0;
            }

            await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            if (unavailable >= TmdbRefresh.UnreachableAfter)
            {
                logger.LogWarning("The refresh of the series' TMDB data stopped: {Source} could not be reached {Failures} times in a row", source.Name, unavailable);
                return new TmdbRefreshReport(due.Count, refreshed, failed, TmdbRefreshStop.Unreachable);
            }
        }

        logger.LogInformation("TMDB data of the series refreshed: {Refreshed} of {Due} shows, {Failed} failed", refreshed, due.Count, failed);
        return new TmdbRefreshReport(due.Count, refreshed, failed);
    }

    private async Task RefreshOneAsync(TrackedShow show, CancellationToken cancellationToken)
    {
        if (TmdbDataAgePolicy.RefreshWay(show.LinkAt(ServiceId.Tmdb)) == TmdbRefreshWay.Search)
        {
            var decision = await ShowSearch.MatchAsync(source, show.ShowTitle, show.ShowYear, cancellationToken).ConfigureAwait(false);
            show.ApplyAutomaticMatch(ServiceId.Tmdb, decision, clock.UtcNow);
            logger.LogDebug("Searched {Show} again: {State} {Name} ({Candidates} candidates)", Display(show), decision.State, decision.Match?.Name, decision.Candidates.Count);
        }

        if (show.LinkAt(ServiceId.Tmdb) is { IsLinked: true } linked && linked.NumericId() is { } id)
        {
            var reference = await source.GetShowAsync(id, cancellationToken).ConfigureAwait(false);
            show.ApplyReference(ServiceId.Tmdb, reference, clock.UtcNow);
            logger.LogDebug("TMDB data of {Show} refreshed: {Status}, {Episodes} episodes", Display(show), reference.Status, reference.Episodes.Count);
        }
    }

    private static string Display(TrackedShow show) => show.ShowYear is { } year ? $"{show.ShowTitle} ({year})" : show.ShowTitle;
}

/// <summary>
/// Refreshes the TMDB data of the films of the movie libraries and of their film series that is six months old
/// (<see cref="TmdbDataAgePolicy"/>, TMDB's terms): a linked film's details are read again (title, collection, runtime), a film waiting
/// for the user's confirmation after a search is searched again, then each series one of the present films belongs to is read again.
/// Oldest first, every entry saved at once, through the same paced TMDB adapter as the checks; Plex's ids and the user's decisions are
/// never changed. A failure is recorded on the film (its data stays until the grace ends); a rejected key or TMDB out of reach stops the
/// run. Without a key nothing is read. Runs in the background under <see cref="TmdbCheckGate"/>; cancelling keeps what was saved.
/// </summary>
/// <param name="sources">The reference databases (TMDB while it is turned on).</param>
/// <param name="catalog">Catalogue read model (only present films are refreshed).</param>
/// <param name="films">Tracked films.</param>
/// <param name="collections">Film series.</param>
/// <param name="unitOfWork">Unit of work.</param>
/// <param name="clock">Clock.</param>
/// <param name="logger">Logger.</param>
public sealed class RefreshFilmTmdbDataHandler(
    MetadataSources sources, ICatalogReadModel catalog, ITrackedFilmRepository films, IFilmCollectionRepository collections, IUnitOfWork unitOfWork, IClock clock,
    ILogger<RefreshFilmTmdbDataHandler> logger)
{
    private readonly IFilmMetadataSource source = sources.FilmSourceIfOn(ServiceId.Tmdb);

    /// <summary>Refreshes what is due.</summary>
    /// <param name="cancellationToken">Cancellation token (a check or a decision of the page, or the app's exit).</param>
    /// <returns>The report.</returns>
    public async Task<TmdbRefreshReport> HandleAsync(CancellationToken cancellationToken)
    {
        var now = clock.UtcNow;
        var present = (await FilmSeriesCatalogue.OwnedFilmsAsync(catalog, cancellationToken).ConfigureAwait(false)).Select(film => film.Key).ToHashSet(StringComparer.Ordinal);
        var tracked = (await films.GetAllAsync(cancellationToken).ConfigureAwait(false)).Where(film => present.Contains(film.FilmKey)).ToList();
        var dueFilms = tracked
            .Where(film => TmdbDataAgePolicy.IsRefreshDue(TmdbDataAgePolicy.Evaluate(film.LinkAt(ServiceId.Tmdb), now)) &&
                           TmdbDataAgePolicy.RefreshWay(film.LinkAt(ServiceId.Tmdb)) != TmdbRefreshWay.None)
            .OrderBy(film => film.LinkAt(ServiceId.Tmdb)!.DataObtainedAtUtc)
            .ToList();
        var known = await collections.GetAllAsync(cancellationToken).ConfigureAwait(false);
        var dueSeries = DueSeries(tracked, known, now);
        var due = dueFilms.Count + dueSeries.Count;
        if (due == 0)
        {
            logger.LogDebug("TMDB data of the films: nothing six months old");
            return TmdbRefreshReport.Nothing;
        }

        if (MetadataSources.IsNone(source))
        {
            logger.LogInformation("TMDB data of {Films} films and {Series} film series is six months old but TMDB is turned off — not refreshed (removed {Grace} days after six months)",
                dueFilms.Count, dueSeries.Count, TmdbDataAgePolicy.RemovalGrace.TotalDays);
            return new TmdbRefreshReport(due, 0, 0, TmdbRefreshStop.TurnedOff);
        }

        if (!source.IsConfigured)
        {
            logger.LogInformation("TMDB data of {Films} films and {Series} film series is six months old but no {Source} key is set — not refreshed (removed {Grace} days after six months)",
                dueFilms.Count, dueSeries.Count, source.Name, TmdbDataAgePolicy.RemovalGrace.TotalDays);
            return new TmdbRefreshReport(due, 0, 0, TmdbRefreshStop.NoKey);
        }

        logger.LogInformation("Refreshing the TMDB data of {Films} films and {Series} film series (six months old)", dueFilms.Count, dueSeries.Count);
        var run = new Run();
        foreach (var film in dueFilms)
        {
            var stop = await TryAsync(run, () => RefreshOneAsync(film, cancellationToken), ex =>
            {
                film.RecordCheckFailure(ServiceId.Tmdb, ex.Message, clock.UtcNow);
                logger.LogWarning("The TMDB data of {Film} could not be refreshed: {Kind} {Message} — tried again until {RemovalDue:yyyy-MM-dd}, then removed",
                    Display(film), ex.Kind, ex.Message, film.LinkAt(ServiceId.Tmdb)?.DataObtainedAtUtc is { } obtained ? TmdbDataAgePolicy.RemovalDueAtUtc(obtained) : now);
            }, cancellationToken).ConfigureAwait(false);
            if (stop != TmdbRefreshStop.None)
            {
                return new TmdbRefreshReport(due, run.Refreshed, run.Failed, stop);
            }
        }

        // A refreshed film may belong to another series now; the series still due are the ones a present film belongs to.
        foreach (var collection in DueSeries(tracked, known, clock.UtcNow))
        {
            var stop = await TryAsync(run, async () =>
            {
                collection.Apply(await source.GetCollectionAsync(int.Parse(collection.ExternalId, CultureInfo.InvariantCulture), cancellationToken).ConfigureAwait(false), clock.UtcNow);
                logger.LogDebug("TMDB data of the film series {Series} refreshed: {Parts} films", collection.Name, collection.Parts.Count);
            }, ex => logger.LogWarning("The TMDB data of the film series {Series} ({Id}) could not be refreshed: {Kind} {Message} — tried again until {RemovalDue:yyyy-MM-dd}, then removed",
                collection.Name, collection.ExternalId, ex.Kind, ex.Message, TmdbDataAgePolicy.RemovalDueAtUtc(collection.ReadAtUtc)), cancellationToken).ConfigureAwait(false);
            if (stop != TmdbRefreshStop.None)
            {
                return new TmdbRefreshReport(due, run.Refreshed, run.Failed, stop);
            }
        }

        logger.LogInformation("TMDB data of the films refreshed: {Refreshed} of {Due} films and film series, {Failed} failed", run.Refreshed, due, run.Failed);
        return new TmdbRefreshReport(due, run.Refreshed, run.Failed);
    }

    private static List<FilmCollection> DueSeries(IReadOnlyList<TrackedFilm> tracked, IReadOnlyList<FilmCollection> known, DateTime nowUtc)
    {
        var referenced = tracked.Select(film => film.LinkAt(ServiceId.Tmdb)).Where(link => link is { IsLinked: true, SeriesId: not null })
            .Select(link => link!.SeriesId!).ToHashSet(StringComparer.Ordinal);
        return [.. known
            .Where(collection => collection.Service == ServiceId.Tmdb && referenced.Contains(collection.ExternalId) &&
                                 TmdbDataAgePolicy.IsRefreshDue(TmdbDataAgePolicy.Evaluate(collection, nowUtc)))
            .OrderBy(collection => collection.ReadAtUtc)];
    }

    private async Task<TmdbRefreshStop> TryAsync(Run run, Func<Task> refresh, Action<MetadataSourceException> failed, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            await refresh().ConfigureAwait(false);
            run.Refreshed++;
            run.Unavailable = 0;
        }
        catch (MetadataSourceException ex) when (ex.Kind == MetadataFailureKind.Unauthorized)
        {
            logger.LogWarning("The refresh of the films' TMDB data stopped: {Source} rejected the key ({Message})", source.Name, ex.Message);
            return TmdbRefreshStop.KeyRejected;
        }
        catch (MetadataSourceException ex)
        {
            run.Failed++;
            failed(ex);
            run.Unavailable = TmdbRefresh.IsUnavailable(ex.Kind) ? run.Unavailable + 1 : 0;
        }

        await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        if (run.Unavailable >= TmdbRefresh.UnreachableAfter)
        {
            logger.LogWarning("The refresh of the films' TMDB data stopped: {Source} could not be reached {Failures} times in a row", source.Name, run.Unavailable);
            return TmdbRefreshStop.Unreachable;
        }

        return TmdbRefreshStop.None;
    }

    private async Task RefreshOneAsync(TrackedFilm film, CancellationToken cancellationToken)
    {
        if (TmdbDataAgePolicy.RefreshWay(film.LinkAt(ServiceId.Tmdb)) == TmdbRefreshWay.Search)
        {
            var decision = await FilmSearch.MatchAsync(source, film.Title, film.Year, cancellationToken).ConfigureAwait(false);
            film.ApplyAutomaticMatch(ServiceId.Tmdb, decision, clock.UtcNow);
            logger.LogDebug("Searched {Film} again: {State} {Title} ({Candidates} candidates)", Display(film), decision.State, decision.Match?.Name, decision.Candidates.Count);
        }

        if (film.LinkAt(ServiceId.Tmdb) is { IsLinked: true } linked && linked.NumericId() is { } id)
        {
            var reference = await source.GetFilmAsync(id, cancellationToken).ConfigureAwait(false);
            film.ApplyDetails(ServiceId.Tmdb, reference, clock.UtcNow);
            logger.LogDebug("TMDB data of {Film} refreshed: {Title}, series {Series}, {Runtime} min", Display(film), reference.Title, reference.CollectionName ?? "-", reference.RuntimeMinutes);
        }
    }

    private static string Display(TrackedFilm film) => film.Year is { } year ? $"{film.Title} ({year})" : film.Title;

    private sealed class Run
    {
        public int Refreshed { get; set; }

        public int Failed { get; set; }

        public int Unavailable { get; set; }
    }
}

/// <summary>
/// Removes the TMDB data that could not be refreshed within six months and the grace (<see cref="TmdbDataAgePolicy"/>, TMDB's
/// terms) — of one page: the shows' (name, IMDb id, status, dates, episodes, candidates), or the films' (TMDB title, collection name,
/// runtime, candidates) and the film series' (name, films). Only TMDB's data of that entry goes: the TMDB ids, the user's decisions and
/// everything else stay; the entry then reads as needing a new check. Every removal is logged with what and why. Idempotent. Runs after
/// the background refresh of the same page.
/// </summary>
/// <param name="shows">Tracked shows.</param>
/// <param name="films">Tracked films.</param>
/// <param name="collections">Film series.</param>
/// <param name="unitOfWork">Unit of work.</param>
/// <param name="clock">Clock.</param>
/// <param name="logger">Logger.</param>
public sealed class RemoveExpiredTmdbDataHandler(
    ITrackedShowRepository shows, ITrackedFilmRepository films, IFilmCollectionRepository collections, IUnitOfWork unitOfWork, IClock clock,
    ILogger<RemoveExpiredTmdbDataHandler> logger)
{
    /// <summary>Removes what expired.</summary>
    /// <param name="lane">The page: the series, or the films and film series.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The entries whose TMDB data was removed.</returns>
    public async Task<int> HandleAsync(TmdbLane lane, CancellationToken cancellationToken)
    {
        var now = clock.UtcNow;
        var removed = 0;
        if (lane == TmdbLane.Series)
        {
            foreach (var show in (await shows.GetAllAsync(cancellationToken).ConfigureAwait(false))
                         .Where(show => TmdbDataAgePolicy.Evaluate(show.LinkAt(ServiceId.Tmdb), now) == TmdbDataAge.RemovalDue))
            {
                var obtained = show.LinkAt(ServiceId.Tmdb)!.DataObtainedAtUtc;
                if (show.RemoveServiceData(ServiceId.Tmdb, now))
                {
                    removed++;
                    logger.LogInformation(
                        "TMDB data of the show {Show} removed (name, IMDb id, status, dates, episodes, candidates; the link, ignores and numbering kept): obtained {Obtained:yyyy-MM-dd}, {Why}",
                        show.ShowYear is { } year ? $"{show.ShowTitle} ({year})" : show.ShowTitle, obtained, Why(show.LinkAt(ServiceId.Tmdb)!.LastError));
                }
            }
        }
        else
        {
            foreach (var film in (await films.GetAllAsync(cancellationToken).ConfigureAwait(false))
                         .Where(film => TmdbDataAgePolicy.Evaluate(film.LinkAt(ServiceId.Tmdb), now) == TmdbDataAge.RemovalDue))
            {
                var obtained = film.LinkAt(ServiceId.Tmdb)!.DataObtainedAtUtc;
                if (film.RemoveServiceData(ServiceId.Tmdb, now))
                {
                    removed++;
                    logger.LogInformation(
                        "TMDB data of the film {Film} removed (TMDB title, series name, runtime, candidates; the TMDB ids and the match kept): obtained {Obtained:yyyy-MM-dd}, {Why}",
                        film.Year is { } year ? $"{film.Title} ({year})" : film.Title, obtained, Why(film.LinkAt(ServiceId.Tmdb)!.LastError));
                }
            }

            foreach (var collection in (await collections.GetAllAsync(cancellationToken).ConfigureAwait(false))
                         .Where(collection => collection.Service == ServiceId.Tmdb && TmdbDataAgePolicy.Evaluate(collection, now) == TmdbDataAge.RemovalDue))
            {
                var name = collection.Name;
                var parts = collection.Parts.Count;
                if (collection.RemoveData(now))
                {
                    removed++;
                    logger.LogInformation(
                        "TMDB data of the film series {Series} ({Id}) removed (name and {Parts} films; the ignores kept): read {Read:yyyy-MM-dd}, not refreshed within six months and {Grace} days",
                        name, collection.ExternalId, parts, collection.ReadAtUtc, TmdbDataAgePolicy.RemovalGrace.TotalDays);
                }
            }
        }

        if (removed > 0)
        {
            await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            logger.LogInformation("TMDB data older than six months and {Grace} days removed from {Removed} entries ({Lane})", TmdbDataAgePolicy.RemovalGrace.TotalDays, removed, lane);
        }

        return removed;
    }

    private static string Why(string? lastError) =>
        lastError is { } error
            ? $"not refreshed within six months and {TmdbDataAgePolicy.RemovalGrace.TotalDays} days (the last try failed: {error})"
            : $"not refreshed within six months and {TmdbDataAgePolicy.RemovalGrace.TotalDays} days (no TMDB key, or nothing to read it from)";
}
