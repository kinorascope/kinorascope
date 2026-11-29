using Microsoft.Extensions.Logging;
using Kinorascope.Application.Abstractions;
using Kinorascope.Application.OnlineServices;
using Kinorascope.Domain.Collection;
using Kinorascope.Domain.Common;

namespace Kinorascope.Application.Collection;

/// <summary>Request of <em>Check series</em>.</summary>
/// <param name="CheckAll">Check every show again (also finished shows and shows the search did not find).</param>
/// <param name="OnlyShow">Check just this show (the user's single-show refresh).</param>
public sealed record CheckSeriesCommand(bool CheckAll = false, ShowKey? OnlyShow = null);

/// <summary>Progress of a check.</summary>
/// <param name="Processed">Shows done.</param>
/// <param name="Total">Shows to check.</param>
/// <param name="Current">The show being checked.</param>
public sealed record SeriesCheckProgress(int Processed, int Total, string? Current);

/// <summary>Result of a check.</summary>
/// <param name="Shows">Shows in the catalogue.</param>
/// <param name="Checked">Shows checked now.</param>
/// <param name="Updated">Shows whose reference data was downloaded.</param>
/// <param name="NeedsConfirmation">Shows waiting for the user's confirmation (all, not only the new ones).</param>
/// <param name="NotFound">Shows the search did not find (all).</param>
/// <param name="Failed">Shows whose check failed now.</param>
public sealed record SeriesCheckReport(int Shows, int Checked, int Updated, int NeedsConfirmation, int NotFound, int Failed);

/// <summary>
/// The show search of a check: the title with the first-air year, then without it when nothing is found (TMDB's year filter is
/// exact — a show listed one year off is found without it), decided by <see cref="ShowMatchPolicy"/>.
/// </summary>
public static class ShowSearch
{
    /// <summary>Matches a show.</summary>
    /// <param name="source">The reference database.</param>
    /// <param name="title">Show title from the catalogue.</param>
    /// <param name="year">Show year from the catalogue.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The decision.</returns>
    public static async Task<ShowMatchDecision> MatchAsync(ISeriesMetadataSource source, string title, int? year, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        var hits = await source.SearchShowsAsync(title, year, cancellationToken).ConfigureAwait(false);
        if (hits.Count == 0 && year is not null)
        {
            hits = await source.SearchShowsAsync(title, null, cancellationToken).ConfigureAwait(false);
        }

        return ShowMatchPolicy.Decide(title, year, hits);
    }
}

/// <summary>
/// <em>Check series</em>: tracks every show of the series libraries, matches the shows that are due
/// (<see cref="ShowRefreshPolicy"/>) against the reference database (<see cref="ShowMatchPolicy"/>) and downloads their episode
/// lists. Owner decisions are never overwritten; every show is saved as soon as it is done, so a cancelled check keeps its
/// progress. A rejected key stops the check; any other failure is recorded on the show and the check goes on. Reads the
/// catalogue only — no media file is touched (Rule #1). A background refresh of the series' TMDB data gives way to it
/// (<see cref="TmdbCheckGate"/>).
/// </summary>
/// <param name="sources">The reference databases (the first one turned on that knows shows' episodes answers).</param>
/// <param name="owned">Owned episodes of the catalogue.</param>
/// <param name="shows">Tracked shows.</param>
/// <param name="unitOfWork">Unit of work.</param>
/// <param name="clock">Clock.</param>
/// <param name="gate">Keeps the background refresh away while the check runs.</param>
/// <param name="logger">Logger.</param>
public sealed class CheckSeriesHandler(
    MetadataSources sources,
    IOwnedEpisodeReadModel owned,
    ITrackedShowRepository shows,
    IUnitOfWork unitOfWork,
    IClock clock,
    TmdbCheckGate gate,
    ILogger<CheckSeriesHandler> logger)
{
    private readonly IReadOnlyList<ISeriesMetadataSource> _sources = sources.ShowSources(ServiceCapability.ShowEpisodes);

    /// <summary>Error code when no key is configured.</summary>
    public const string NoKeyCode = "Series.NoKey";

    /// <summary>Error code when the key was rejected.</summary>
    public const string KeyRejectedCode = "Series.KeyRejected";

    /// <summary>Runs the check.</summary>
    /// <param name="command">The request.</param>
    /// <param name="progress">Progress receiver.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The report, or a failure when no key is configured or it was rejected.</returns>
    public async Task<Result<SeriesCheckReport>> HandleAsync(CheckSeriesCommand command, IProgress<SeriesCheckProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (_sources.Count == 0)
        {
            return Result.Failure<SeriesCheckReport>(new Error(MetadataSources.NoServiceCode, "No service that knows shows is turned on — Settings → Online services."));
        }

        // A service that needs a key and has none is passed over; the next one in the order answers (TVmaze needs none).
        var usable = _sources.Where(source => source.IsConfigured).ToList();
        if (usable.Count == 0)
        {
            return Result.Failure<SeriesCheckReport>(new Error(NoKeyCode, $"No {_sources[0].Name} API key is set — enter it in Settings → Online services."));
        }

        using var lease = await gate.EnterCheckAsync(TmdbLane.Series, cancellationToken).ConfigureAwait(false);
        var ownedShows = await owned.GetOwnedShowsAsync(cancellationToken).ConfigureAwait(false);
        var tracked = await TrackAllAsync(ownedShows, cancellationToken).ConfigureAwait(false);
        var now = clock.UtcNow;
        var order = usable.Select(source => source.Service).ToList();
        var due = tracked
            .Where(t => command.OnlyShow is { } only ? only.Matches(t) : IsDue(t, order, command.CheckAll, now))
            .OrderBy(t => t.ShowTitle, StringComparer.OrdinalIgnoreCase)
            .ToList();
        logger.LogInformation("Series check started: {Due} of {Shows} shows due (check all: {CheckAll}; services {Services})",
            due.Count, tracked.Count, command.CheckAll, string.Join(" → ", order));

        int processed = 0, updated = 0, failed = 0;
        foreach (var show in due)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new SeriesCheckProgress(processed, due.Count, Display(show)));
            foreach (var source in usable.ToList())
            {
                try
                {
                    if (await CheckAtAsync(source, show, order, command.OnlyShow is not null, cancellationToken).ConfigureAwait(false))
                    {
                        updated++;
                    }
                }
                catch (MetadataSourceException ex) when (ex.Kind == MetadataFailureKind.Unauthorized)
                {
                    logger.LogWarning("Series check: {Source} rejected the API key ({Message}) — not asked again in this check", source.Name, ex.Message);
                    usable.Remove(source);
                    if (usable.Count == 0)
                    {
                        await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                        return Result.Failure<SeriesCheckReport>(new Error(KeyRejectedCode, $"{source.Name} rejected the API key: {ex.Message}"));
                    }

                    continue;
                }
                catch (MetadataSourceException ex)
                {
                    // A passing failure (network, the service down) is recorded; the next service is not asked for this show.
                    failed++;
                    show.RecordCheckFailure(source.Service, ex.Message, clock.UtcNow);
                    logger.LogWarning("Check of {Show} at {Source} failed: {Kind} {Message}", Display(show), source.Name, ex.Kind, ex.Message);
                    break;
                }

                // The first service that has the show answers; the next one is asked only when it has nothing for it.
                if (TrackedShow.HasTheShow(show.LinkAt(source.Service)))
                {
                    break;
                }
            }

            await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            processed++;
        }

        progress?.Report(new SeriesCheckProgress(processed, due.Count, null));
        var report = new SeriesCheckReport(
            tracked.Count,
            processed,
            updated,
            tracked.Count(t => t.AnsweringLink(order)?.State == ShowMatchState.NeedsConfirmation && !t.IsIgnored),
            tracked.Count(t => t.AnsweringLink(order)?.State == ShowMatchState.NotFound && !t.IsIgnored),
            failed);
        logger.LogInformation(
            "Series check finished: {Checked} checked, {Updated} updated, {NeedsConfirmation} need confirmation, {NotFound} not found, {Failed} failed",
            report.Checked, report.Updated, report.NeedsConfirmation, report.NotFound, report.Failed);
        return Result.Success(report);
    }

    /// <summary>
    /// Returns whether a show is due at a service of the order: the services are looked at in order up to the first one that has the show
    /// — a show one service did not find is due at the next one.
    /// </summary>
    /// <param name="show">The show.</param>
    /// <param name="order">The services in order.</param>
    /// <param name="checkAll">Whether every show is checked again.</param>
    /// <param name="nowUtc">Now (UTC).</param>
    /// <returns><see langword="true"/> when due.</returns>
    internal static bool IsDue(TrackedShow show, IReadOnlyList<ServiceId> order, bool checkAll, DateTime nowUtc)
    {
        foreach (var service in order)
        {
            var link = show.LinkAt(service);
            if (ShowRefreshPolicy.IsDue(show, link, checkAll, nowUtc))
            {
                return true;
            }

            if (TrackedShow.HasTheShow(link))
            {
                return false;
            }
        }

        return false;
    }

    /// <summary>Loads the tracked shows and starts tracking the shows of the catalogue that are new (saved at once).</summary>
    private async Task<List<TrackedShow>> TrackAllAsync(IReadOnlyList<OwnedShow> ownedShows, CancellationToken cancellationToken)
    {
        var all = (await shows.GetAllAsync(cancellationToken).ConfigureAwait(false)).ToList();
        var inCatalogue = new List<TrackedShow>();
        foreach (var show in ownedShows)
        {
            var existing = all.FirstOrDefault(show.Key.Matches);
            if (existing is null)
            {
                existing = TrackedShow.Track(show.Key.LibraryId, show.Key.ShowTitle, show.Key.ShowYear, clock.UtcNow);
                shows.Add(existing);
                all.Add(existing);
                logger.LogDebug("Tracking new show {Show}", Display(existing));
            }

            inCatalogue.Add(existing);
        }

        await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return inCatalogue;
    }

    /// <summary>
    /// Checks a show at one service: a show not matched there yet is looked up by its IMDb id when one is known (the user's, or another
    /// service's — the crosswalk), else searched by its title; a linked show's episodes are downloaded.
    /// </summary>
    private async Task<bool> CheckAtAsync(ISeriesMetadataSource source, TrackedShow show, IReadOnlyList<ServiceId> order, bool singleShow, CancellationToken cancellationToken)
    {
        var service = source.Service;
        var current = show.LinkAt(service);
        if ((current?.State ?? ShowMatchState.Unchecked) is ShowMatchState.Unchecked or ShowMatchState.NotFound ||
            (singleShow && current?.IsOwnerDecision != true && current?.IsLinked != true))
        {
            var crosswalked = false;
            if (show.KnownImdbId(order.Where(other => other != service)) is { } imdb &&
                await source.FindByImdbIdAsync(imdb, cancellationToken).ConfigureAwait(false) is { } hit)
            {
                crosswalked = show.ApplyCrosswalk(service, hit, clock.UtcNow);
                logger.LogInformation("Match of {Show} at {Source} by its IMDb id {Imdb}: {Name}", Display(show), source.Name, imdb, hit.Name);
            }

            if (!crosswalked)
            {
                var decision = await ShowSearch.MatchAsync(source, show.ShowTitle, show.ShowYear, cancellationToken).ConfigureAwait(false);
                show.ApplyAutomaticMatch(service, decision, clock.UtcNow);
                logger.LogInformation("Match of {Show} at {Source}: {State} {Name} (similarity {Similarity}, {Candidates} candidates)",
                    Display(show), source.Name, decision.State, decision.Match?.Name, decision.Match?.Similarity, decision.Candidates.Count);
            }
        }

        if (show.LinkAt(service) is not { IsLinked: true } linked || linked.NumericId() is not { } id)
        {
            return false;
        }

        var reference = await source.GetShowAsync(id, cancellationToken).ConfigureAwait(false);
        show.ApplyReference(service, reference, clock.UtcNow);
        logger.LogDebug("Reference of {Show} at {Source}: {Status}, {Episodes} episodes, next {Next}", Display(show), source.Name, reference.Status,
            reference.Episodes.Count, reference.Next is { } next ? $"S{next.Season:00}E{next.Number:00} {next.AirDate}" : "none");
        return true;
    }

    private static string Display(TrackedShow show) => show.ShowYear is { } year ? $"{show.ShowTitle} ({year})" : show.ShowTitle;
}
