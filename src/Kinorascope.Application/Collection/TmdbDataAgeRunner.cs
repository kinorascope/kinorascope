using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Kinorascope.Application.Health;

namespace Kinorascope.Application.Collection;

/// <summary>How the background run went for one page.</summary>
public enum TmdbLaneOutcome
{
    /// <summary>Refreshed what was due (or nothing was) and removed what expired.</summary>
    Done = 0,

    /// <summary>A check of the page runs: the page was left alone (tried again later).</summary>
    Busy = 1,

    /// <summary>A check or a decision of the page came: the run gave way (tried again later; what was saved stays).</summary>
    Interrupted = 2,

    /// <summary>An unexpected error (logged; tried again later).</summary>
    Failed = 3,
}

/// <summary>One page's part of a background run.</summary>
/// <param name="Outcome">How it went.</param>
/// <param name="Refresh">What the refresh did, when it ran.</param>
/// <param name="Removed">Entries whose expired TMDB data was removed.</param>
public sealed record TmdbLaneRun(TmdbLaneOutcome Outcome, TmdbRefreshReport? Refresh = null, int Removed = 0);

/// <summary>What one background run of the TMDB data keeping did.</summary>
/// <param name="Series">The series (page <i>Completeness</i>).</param>
/// <param name="Films">The films and film series (page <i>Film series</i>).</param>
/// <param name="HealthRevised">Health records whose length finding followed TMDB's runtime.</param>
public sealed record TmdbAgeRunReport(TmdbLaneRun Series, TmdbLaneRun Films, int HealthRevised)
{
    /// <summary>
    /// Gets a value indicating whether both pages were done to the end (otherwise the run is repeated soon: a page that was busy or gave
    /// way, a rejected key, TMDB out of reach). Without a key there is nothing to repeat — the removal ran.
    /// </summary>
    public bool Complete => Finished(Series) && Finished(Films);

    /// <summary>Gets a value indicating whether anything the pages show changed.</summary>
    public bool Changed => HealthRevised > 0 || Changes(Series) || Changes(Films);

    private static bool Finished(TmdbLaneRun lane) =>
        lane.Outcome == TmdbLaneOutcome.Done && lane.Refresh?.Stop is null or TmdbRefreshStop.None or TmdbRefreshStop.NoKey or TmdbRefreshStop.TurnedOff;

    private static bool Changes(TmdbLaneRun lane) => lane.Removed > 0 || (lane.Refresh is { } refresh && refresh.Refreshed + refresh.Failed > 0);
}

/// <summary>
/// The background keeping of TMDB data (TMDB's terms: nothing cached longer than six months — <see cref="Domain.Collection.TmdbDataAgePolicy"/>):
/// for each page — the series, then the films and film series — refreshes what is six months old and removes what could not be
/// refreshed within the grace, then lets the health check's length findings follow TMDB's runtimes. A page whose check runs is left
/// for later; a check or a decision of a page that comes stops its part (<see cref="TmdbCheckGate"/>). One run at a time; the
/// desktop app runs it a few minutes after the start and then about once a day.
/// </summary>
/// <param name="scopes">Scope factory (one scope per page — its own database context).</param>
/// <param name="gate">The gate shared with the checks.</param>
/// <param name="logger">Logger.</param>
public sealed class TmdbDataAgeRunner(IServiceScopeFactory scopes, TmdbCheckGate gate, ILogger<TmdbDataAgeRunner> logger)
{
    private readonly SemaphoreSlim _running = new(1, 1);

    /// <summary>Runs once.</summary>
    /// <param name="stoppingToken">The app's stopping token.</param>
    /// <returns>What it did.</returns>
    public async Task<TmdbAgeRunReport> RunOnceAsync(CancellationToken stoppingToken)
    {
        await _running.WaitAsync(stoppingToken).ConfigureAwait(false);
        try
        {
            logger.LogInformation("Keeping the TMDB data: refreshing what is six months old, removing what could not be refreshed");
            var series = await RunLaneAsync(TmdbLane.Series, stoppingToken).ConfigureAwait(false);
            var films = await RunLaneAsync(TmdbLane.Films, stoppingToken).ConfigureAwait(false);
            var revised = await ReviseHealthAsync(stoppingToken).ConfigureAwait(false);
            var report = new TmdbAgeRunReport(series, films, revised);
            logger.LogInformation(
                "Keeping the TMDB data done: series {SeriesOutcome} ({SeriesRefreshed} refreshed, {SeriesFailed} failed, {SeriesRemoved} removed), films {FilmsOutcome} ({FilmsRefreshed} refreshed, {FilmsFailed} failed, {FilmsRemoved} removed), {Revised} health findings revised",
                series.Outcome, series.Refresh?.Refreshed ?? 0, series.Refresh?.Failed ?? 0, series.Removed,
                films.Outcome, films.Refresh?.Refreshed ?? 0, films.Refresh?.Failed ?? 0, films.Removed, revised);
            return report;
        }
        finally
        {
            _running.Release();
        }
    }

    private async Task<TmdbLaneRun> RunLaneAsync(TmdbLane lane, CancellationToken stoppingToken)
    {
        stoppingToken.ThrowIfCancellationRequested();
        using var lease = gate.TryEnterBackground(lane, stoppingToken);
        if (lease is null)
        {
            logger.LogInformation("Keeping the TMDB data of the {Lane}: a check of the page runs — left for later", Name(lane));
            return new TmdbLaneRun(TmdbLaneOutcome.Busy);
        }

        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var provider = scope.ServiceProvider;
            var refresh = lane == TmdbLane.Series
                ? await provider.GetRequiredService<RefreshShowTmdbDataHandler>().HandleAsync(lease.Token).ConfigureAwait(false)
                : await provider.GetRequiredService<RefreshFilmTmdbDataHandler>().HandleAsync(lease.Token).ConfigureAwait(false);
            var removed = await provider.GetRequiredService<RemoveExpiredTmdbDataHandler>().HandleAsync(lane, lease.Token).ConfigureAwait(false);
            return new TmdbLaneRun(TmdbLaneOutcome.Done, refresh, removed);
        }
        catch (OperationCanceledException) when (lease.Token.IsCancellationRequested && !stoppingToken.IsCancellationRequested)
        {
            logger.LogInformation("Keeping the TMDB data of the {Lane} gave way to a check or a decision of the page — what was saved stays, the rest later", Name(lane));
            return new TmdbLaneRun(TmdbLaneOutcome.Interrupted);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Keeping the TMDB data of the {Lane} failed", Name(lane));
            return new TmdbLaneRun(TmdbLaneOutcome.Failed);
        }
    }

    private async Task<int> ReviseHealthAsync(CancellationToken stoppingToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<SyncHealthRuntimesHandler>().HandleAsync(stoppingToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Letting the health findings follow TMDB's runtimes failed");
            return 0;
        }
    }

    private static string Name(TmdbLane lane) => lane == TmdbLane.Series ? "series" : "films";
}
