using Microsoft.Extensions.Logging;
using Kinorascope.Application.OnlineServices;
using Kinorascope.Desktop.ViewModels;
using Kinorascope.Domain.Common;

namespace Kinorascope.Desktop.Services;

/// <summary>
/// The checks after <i>Sync libraries</i>: the new and
/// replaced titles go through <i>Check films</i> (their TMDB runtimes first — the length check needs them), <i>Check series</i> and
/// the files' health, one check after the other in the background. Each runs on its page, so the page shows its progress; a check
/// that already runs is waited for; without a TMDB key, or with the services they need turned off, the two online checks are skipped quietly.
/// </summary>
/// <param name="films">The page <i>Film series</i>.</param>
/// <param name="series">The page <i>Completeness</i>.</param>
/// <param name="health">The page <i>Health</i>.</param>
/// <param name="bitrate">The bitrate graphs of the new and replaced titles — queued at once in the measurement line.</param>
/// <param name="services">The online services: a check whose feature does not work with the services turned on is skipped.</param>
/// <param name="logger">Logger.</param>
public sealed class SyncFollowUps(
    FilmSeriesViewModel films, CompletenessViewModel series, HealthViewModel health, Application.Bitrate.BitrateAfterSync bitrate, OnlineServiceRegistry services,
    ILogger<SyncFollowUps> logger)
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    private bool Works(AppFeature feature) => services.State(feature) == FeatureState.Available;

    /// <summary>Returns the pages that check the new and replaced titles after a sync, in their order (only what works here).</summary>
    /// <returns>For example "Film series, Completeness, then Health".</returns>
    public string PagesText()
    {
        var pages = new List<string>();
        if (Works(AppFeature.FilmSeries))
        {
            pages.Add(Resources.Strings.Nav_FilmSeries);
        }

        if (Works(AppFeature.SeriesCompleteness))
        {
            pages.Add(Resources.Strings.Nav_Completeness);
        }

        return pages.Count == 0 ? Resources.Strings.Nav_Health
            : string.Format(System.Globalization.CultureInfo.CurrentCulture, Resources.Strings.Libraries_SyncFollowUpsThen, string.Join(", ", pages), Resources.Strings.Nav_Health);
    }

    /// <summary>Checks the new and replaced titles of a sync.</summary>
    /// <param name="titles">The titles.</param>
    /// <returns>A task.</returns>
    public async Task RunAsync(IReadOnlyCollection<MediaItemId> titles)
    {
        ArgumentNullException.ThrowIfNull(titles);

        // The measurement line runs on its own, one file after another: it starts at once, beside the checks below.
        await bitrate.OnSyncedAsync([.. titles]).ConfigureAwait(true);

        // Two syncs in a row: the second one's checks wait for the first one's.
        await _gate.WaitAsync().ConfigureAwait(true);
        try
        {
            logger.LogInformation("After the sync: {Titles} new or replaced titles — Check films, Check series, then their files' health", titles.Count);
            // The film check also reads TMDB's runtimes; without film series (no TMDB) the health check reads them from Wikidata itself.
            if (Works(AppFeature.FilmSeries))
            {
                await films.CheckAfterSyncAsync().ConfigureAwait(true);
            }

            if (Works(AppFeature.SeriesCompleteness))
            {
                await series.CheckAfterSyncAsync().ConfigureAwait(true);
            }

            await health.CheckAfterSyncAsync(titles).ConfigureAwait(true);
            logger.LogInformation("The checks after the sync are done");
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "The checks after the sync failed");
        }
        finally
        {
            _gate.Release();
        }
    }
}
