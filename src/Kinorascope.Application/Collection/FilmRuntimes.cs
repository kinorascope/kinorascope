using Microsoft.Extensions.Logging;
using Kinorascope.Application.Abstractions;
using Kinorascope.Application.Catalog;
using Kinorascope.Application.OnlineServices;
using Kinorascope.Domain.Collection;
using Kinorascope.Domain.Common;

namespace Kinorascope.Application.Collection;

/// <summary>A film's ids for a lookup at another service.</summary>
/// <param name="Key">The film key.</param>
/// <param name="TmdbId">Its TMDB id, when known.</param>
/// <param name="ImdbId">Its IMDb id, when known.</param>
public sealed record FilmIds(string Key, int? TmdbId, string? ImdbId);

/// <summary>What a service has for a film found by its ids.</summary>
/// <param name="Key">The film key.</param>
/// <param name="ExternalId">The entry's id at the service (<c>Q…</c> at Wikidata).</param>
/// <param name="RuntimeMinutes">Its running time, when the service has one.</param>
public sealed record FilmCrosswalkAnswer(string Key, string ExternalId, int? RuntimeMinutes);

/// <summary>
/// A service that finds films by their ids at other services and gives their running time (Wikidata). Only ids
/// are sent. Implementations throw <see cref="MetadataSourceException"/>.
/// </summary>
public interface IFilmCrosswalkSource
{
    /// <summary>Gets the service.</summary>
    ServiceId Service { get; }

    /// <summary>Gets its name.</summary>
    string Name { get; }

    /// <summary>Looks films up by their ids (the source batches the call).</summary>
    /// <param name="films">The films.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The films found (a film not found has no answer).</returns>
    Task<IReadOnlyList<FilmCrosswalkAnswer>> LookUpAsync(IReadOnlyList<FilmIds> films, CancellationToken cancellationToken);
}

/// <summary>What a runtime check did.</summary>
/// <param name="Films">Films of the movie libraries.</param>
/// <param name="Asked">Films asked for now.</param>
/// <param name="Found">Of those, found.</param>
/// <param name="WithRuntime">Of those, with a running time.</param>
public sealed record FilmRuntimeReport(int Films, int Asked, int Found, int WithRuntime)
{
    /// <summary>Gets the report of a check with nothing to do.</summary>
    public static FilmRuntimeReport Nothing { get; } = new(0, 0, 0, 0);
}

/// <summary>
/// The films' running times from a crosswalk service (Wikidata) for <i>Health</i>'s length check — the way without TMDB (the Store edition)
/// and for films TMDB has no runtime of: each film of the movie libraries is tracked, its TMDB / IMDb id taken from Plex (when on) or from
/// the TMDB link Plex gave (or TMDB's own while TMDB is on), and the films that are due — never asked, a miss or a film found without a
/// runtime older than 30 days, a runtime older than 180 days, and no earlier service in the order with a runtime — are looked up in
/// batches; every batch is saved. Reads the catalogue only; only ids are sent.
/// </summary>
/// <param name="crosswalks">The crosswalk services built in.</param>
/// <param name="services">The services, their switches and order.</param>
/// <param name="server">The user's media server (Plex).</param>
/// <param name="catalog">Catalogue read model (the present films).</param>
/// <param name="films">Tracked films.</param>
/// <param name="unitOfWork">Unit of work.</param>
/// <param name="clock">Clock.</param>
/// <param name="logger">Logger.</param>
public sealed class CheckFilmRuntimesHandler(
    IEnumerable<IFilmCrosswalkSource> crosswalks,
    OnlineServiceRegistry services,
    IMediaServerLibrary server,
    ICatalogReadModel catalog,
    ITrackedFilmRepository films,
    IUnitOfWork unitOfWork,
    IClock clock,
    ILogger<CheckFilmRuntimesHandler> logger)
{
    /// <summary>A film found with a runtime is asked again after this many days.</summary>
    public const int RefreshDays = 180;

    /// <summary>A film the service did not have is asked again after this many days.</summary>
    public const int RetryMissDays = 30;

    /// <summary>Films per saved batch.</summary>
    public const int Batch = 200;

    /// <summary>Checks.</summary>
    /// <param name="checkAll">Ask every film again.</param>
    /// <param name="cancellationToken">Cancellation token (what was saved stays).</param>
    /// <returns>The report.</returns>
    public async Task<FilmRuntimeReport> HandleAsync(bool checkAll, CancellationToken cancellationToken)
    {
        var source = crosswalks.FirstOrDefault(crosswalk => services.IsOn(crosswalk.Service));
        if (source is null)
        {
            return FilmRuntimeReport.Nothing;
        }

        var owned = await FilmSeriesCatalogue.OwnedFilmsAsync(catalog, cancellationToken).ConfigureAwait(false);
        var tracked = await TrackAllAsync(owned, cancellationToken).ConfigureAwait(false);
        var serverIds = services.IsOn(ServiceId.Plex) ? await ServerIdsAsync(owned, cancellationToken).ConfigureAwait(false) : [];
        var earlier = services.Order(ServiceCapability.FilmRuntime).TakeWhile(service => service != source.Service).ToList();
        var now = clock.UtcNow;
        var due = new List<(TrackedFilm Film, FilmIds Ids)>();
        foreach (var film in tracked)
        {
            if (IdsOf(film, serverIds.GetValueOrDefault(film.FilmKey)) is { } ids && IsDue(film, source.Service, earlier, checkAll, now))
            {
                due.Add((film, ids));
            }
        }

        logger.LogInformation("Film runtimes from {Source}: {Due} of {Films} films due ({WithIds} with a TMDB or IMDb id known)",
            source.Name, due.Count, tracked.Count, tracked.Count(film => IdsOf(film, serverIds.GetValueOrDefault(film.FilmKey)) is not null));
        int found = 0, withRuntime = 0;
        foreach (var batch in due.Chunk(Batch))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var answers = (await source.LookUpAsync([.. batch.Select(entry => entry.Ids)], cancellationToken).ConfigureAwait(false))
                .ToDictionary(answer => answer.Key, StringComparer.Ordinal);
            foreach (var (film, _) in batch)
            {
                if (answers.TryGetValue(film.FilmKey, out var answer))
                {
                    film.ApplyCrosswalk(source.Service, answer.ExternalId, answer.RuntimeMinutes, clock.UtcNow);
                    found++;
                    withRuntime += answer.RuntimeMinutes is > 0 ? 1 : 0;
                }
                else
                {
                    film.RecordCrosswalkMiss(source.Service, clock.UtcNow);
                }
            }

            await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        logger.LogInformation("Film runtimes from {Source}: {Found} of {Asked} found, {WithRuntime} with a running time", source.Name, found, due.Count, withRuntime);
        return new FilmRuntimeReport(tracked.Count, due.Count, found, withRuntime);
    }

    /// <summary>Returns whether a film is due at the crosswalk service.</summary>
    /// <param name="film">The film.</param>
    /// <param name="service">The crosswalk service.</param>
    /// <param name="earlier">The services turned on that answer for runtimes before it.</param>
    /// <param name="checkAll">Ask every film again.</param>
    /// <param name="nowUtc">Now (UTC).</param>
    /// <returns><see langword="true"/> when due.</returns>
    internal static bool IsDue(TrackedFilm film, ServiceId service, IReadOnlyList<ServiceId> earlier, bool checkAll, DateTime nowUtc)
    {
        if (earlier.Any(other => film.LinkAt(other) is { IsLinked: true, RuntimeMinutes: > 0 }))
        {
            return false;
        }

        var link = film.LinkAt(service);
        return checkAll || link is null || link.IsOwnerDecision is false && link.State switch
        {
            ShowMatchState.NotFound => link.SearchedAtUtc is not { } searched || nowUtc - searched >= TimeSpan.FromDays(RetryMissDays),
            // A film found without a running time is asked again as soon as a miss is — Wikidata's items gain durations.
            ShowMatchState.Matched => link.CheckedAtUtc is not { } read ||
                                      nowUtc - read >= TimeSpan.FromDays(link.RuntimeMinutes is > 0 ? RefreshDays : RetryMissDays),
            ShowMatchState.Unchecked => true,
            _ => false,
        };
    }

    /// <summary>A film's ids: Plex's, else the TMDB id of the film's TMDB link when Plex gave it (an id, not TMDB's data).</summary>
    /// <param name="film">The film.</param>
    /// <param name="server">Plex's id of its files.</param>
    /// <returns>The ids, or <see langword="null"/> when none is known.</returns>
    internal FilmIds? IdsOf(TrackedFilm film, ServerFilmId? server)
    {
        var tmdbLink = film.LinkAt(ServiceId.Tmdb);
        var tmdb = server?.TmdbId ?? (tmdbLink is { IsLinked: true } && (tmdbLink.Source == LinkSource.MediaServer || services.IsOn(ServiceId.Tmdb)) ? tmdbLink.NumericId() : null);
        var imdb = server?.ImdbId;
        return tmdb is null && imdb is null ? null : new FilmIds(film.FilmKey, tmdb, imdb);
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

    private async Task<Dictionary<string, ServerFilmId>> ServerIdsAsync(IReadOnlyList<OwnedFilm> owned, CancellationToken cancellationToken)
    {
        var read = await server.ReadFilmsAsync(cancellationToken).ConfigureAwait(false);
        var ids = new Dictionary<string, ServerFilmId>(StringComparer.Ordinal);
        if (read.Status != MediaServerReadStatus.Read)
        {
            logger.LogInformation("{Server} ids not used for the runtimes: {Status} {Message}", server.Name, read.Status, read.Message ?? string.Empty);
            return ids;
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

        return ids;
    }
}
