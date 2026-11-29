using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Kinorascope.Application.Collection;
using Kinorascope.Application.OnlineServices;
using Kinorascope.Domain.Common;

namespace Kinorascope.Desktop.Services;

/// <summary>
/// Keeps the TMDB data no older than six months (TMDB's terms) in the background: <see cref="TmdbDataAgeRunner"/> runs
/// <see cref="StartDelay"/> after the start and then every <see cref="Interval"/> — sooner (<see cref="RetryDelay"/>) when a page was
/// busy with a check, gave way to the user, or TMDB could not be reached or rejected the key. A run that changed anything tells the
/// pages (<see cref="DataChangeHub"/>). Stops with the app; what was saved stays. An edition without TMDB, or TMDB turned off,
/// reads nothing — it only removes TMDB data that is due — and names no refresh in the notification area.
/// </summary>
/// <param name="runner">The runner.</param>
/// <param name="changes">Tells the pages that the data changed.</param>
/// <param name="activities">What runs now (the notification-area panel names the refresh while it runs).</param>
/// <param name="services">The online services (whether TMDB is built in and turned on).</param>
/// <param name="logger">Logger.</param>
public sealed class TmdbDataAgeHostedService(
    TmdbDataAgeRunner runner, DataChangeHub changes, ActivityBoard activities, OnlineServiceRegistry services, ILogger<TmdbDataAgeHostedService> logger) : BackgroundService
{
    /// <summary>The first run after the start (the app and the checks after a sync come first).</summary>
    public static readonly TimeSpan StartDelay = TimeSpan.FromMinutes(5);

    /// <summary>The time between two runs.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromDays(1);

    /// <summary>The time to the next run when a run could not finish.</summary>
    public static readonly TimeSpan RetryDelay = TimeSpan.FromHours(1);

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var delay = StartDelay;
        while (true)
        {
            try
            {
                await Task.Delay(delay, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            try
            {
                TmdbAgeRunReport report;
                using (services.IsOn(ServiceId.Tmdb) ? activities.Begin(ActivityKind.TmdbRefresh) : null)
                {
                    report = await runner.RunOnceAsync(stoppingToken).ConfigureAwait(false);
                }

                if (report.Changed)
                {
                    changes.Notify("TMDB data kept no older than six months");
                }

                delay = report.Complete ? Interval : RetryDelay;
                logger.LogDebug("The next keeping of the TMDB data in {Delay}", delay);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Keeping the TMDB data failed — tried again in {Delay}", RetryDelay);
                delay = RetryDelay;
            }
        }
    }
}
