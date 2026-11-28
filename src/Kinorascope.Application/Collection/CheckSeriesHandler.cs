using Microsoft.Extensions.Logging;
using Kinorascope.Application.Abstractions;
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
/// <param name="source">The reference database.</param>
/// <param name="owned">Owned episodes of the catalogue.</param>
/// <param name="shows">Tracked shows.</param>
/// <param name="unitOfWork">Unit of work.</param>
/// <param name="clock">Clock.</param>
/// <param name="gate">Keeps the background refresh away while the check runs.</param>
/// <param name="logger">Logger.</param>
public sealed class CheckSeriesHandler(
    ISeriesMetadataSource source,
    IOwnedEpisodeReadModel owned,
    ITrackedShowRepository shows,
    IUnitOfWork unitOfWork,
    IClock clock,
    TmdbCheckGate gate,
    ILogger<CheckSeriesHandler> logger)
{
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
        if (!source.IsConfigured)
        {
            return Result.Failure<SeriesCheckReport>(new Error(NoKeyCode, $"No {source.Name} API key is set — enter it in Settings → Online data."));
        }

        using var lease = await gate.EnterCheckAsync(TmdbLane.Series, cancellationToken).ConfigureAwait(false);
        var ownedShows = await owned.GetOwnedShowsAsync(cancellationToken).ConfigureAwait(false);
        var tracked = await TrackAllAsync(ownedShows, cancellationToken).ConfigureAwait(false);
        var now = clock.UtcNow;
        var due = tracked
            .Where(t => command.OnlyShow is { } only ? only.Matches(t) : ShowRefreshPolicy.IsDue(t, command.CheckAll, now))
            .OrderBy(t => t.ShowTitle, StringComparer.OrdinalIgnoreCase)
            .ToList();
        logger.LogInformation("Series check started: {Due} of {Shows} shows due (check all: {CheckAll})", due.Count, tracked.Count, command.CheckAll);

        int processed = 0, updated = 0, failed = 0;
        foreach (var show in due)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new SeriesCheckProgress(processed, due.Count, Display(show)));
            try
            {
                if (await CheckOneAsync(show, command.OnlyShow is not null, cancellationToken).ConfigureAwait(false))
                {
                    updated++;
                }
            }
            catch (MetadataSourceException ex) when (ex.Kind == MetadataFailureKind.Unauthorized)
            {
                logger.LogWarning("Series check stopped: {Source} rejected the API key ({Message})", source.Name, ex.Message);
                return Result.Failure<SeriesCheckReport>(new Error(KeyRejectedCode, $"{source.Name} rejected the API key: {ex.Message}"));
            }
            catch (MetadataSourceException ex)
            {
                failed++;
                show.RecordCheckFailure(ex.Message, clock.UtcNow);
                logger.LogWarning("Check of {Show} failed: {Kind} {Message}", Display(show), ex.Kind, ex.Message);
            }

            await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            processed++;
        }

        progress?.Report(new SeriesCheckProgress(processed, due.Count, null));
        var report = new SeriesCheckReport(
            tracked.Count,
            processed,
            updated,
            tracked.Count(t => t.MatchState == ShowMatchState.NeedsConfirmation && !t.IsIgnored),
            tracked.Count(t => t.MatchState == ShowMatchState.NotFound && !t.IsIgnored),
            failed);
        logger.LogInformation(
            "Series check finished: {Checked} checked, {Updated} updated, {NeedsConfirmation} need confirmation, {NotFound} not found, {Failed} failed",
            report.Checked, report.Updated, report.NeedsConfirmation, report.NotFound, report.Failed);
        return Result.Success(report);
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

    private async Task<bool> CheckOneAsync(TrackedShow show, bool singleShow, CancellationToken cancellationToken)
    {
        if (show.MatchState is ShowMatchState.Unchecked or ShowMatchState.NotFound || (singleShow && !show.IsOwnerDecision && !show.IsLinked))
        {
            var decision = await ShowSearch.MatchAsync(source, show.ShowTitle, show.ShowYear, cancellationToken).ConfigureAwait(false);
            show.ApplyAutomaticMatch(decision, clock.UtcNow);
            logger.LogInformation("Match of {Show}: {State} {Name} (similarity {Similarity}, {Candidates} candidates)",
                Display(show), decision.State, decision.Match?.Name, decision.Match?.Similarity, decision.Candidates.Count);
        }

        if (!show.IsLinked)
        {
            return false;
        }

        var reference = await source.GetShowAsync(show.ExternalId!.Value, cancellationToken).ConfigureAwait(false);
        show.ApplyReference(reference, clock.UtcNow);
        logger.LogDebug("Reference of {Show}: {Status}, {Episodes} episodes, next {Next}", Display(show), reference.Status, reference.Episodes.Count,
            reference.Next is { } next ? $"S{next.Season:00}E{next.Number:00} {next.AirDate}" : "none");
        return true;
    }

    private static string Display(TrackedShow show) => show.ShowYear is { } year ? $"{show.ShowTitle} ({year})" : show.ShowTitle;
}
