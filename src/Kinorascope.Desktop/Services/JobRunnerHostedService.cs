using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Kinorascope.Application.Jobs;

namespace Kinorascope.Desktop.Services;

/// <summary>
/// Hosts the <see cref="JobRunner"/> in the desktop app: resumes a job interrupted by a crash or restart, auto-resumes a
/// quota-paused job after its reset, and on exit stops the pipeline so the job continues at the next start.
/// </summary>
/// <param name="runner">The job runner.</param>
/// <param name="logger">Logger.</param>
public sealed class JobRunnerHostedService(JobRunner runner, ILogger<JobRunnerHostedService> logger) : BackgroundService
{
    /// <summary>How often the runner checks for jobs to resume.</summary>
    public static readonly TimeSpan TickInterval = TimeSpan.FromSeconds(30);

    /// <inheritdoc />
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        try
        {
            await runner.ShutdownAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // The queue is persisted per item; whatever was in flight is re-queued at the next start.
            logger.LogWarning("The job pipeline did not stop within the shutdown timeout");
        }

        await base.StopAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Let the UI come up first.
        await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken).ConfigureAwait(false);
        using var timer = new PeriodicTimer(TickInterval);
        do
        {
            try
            {
                await runner.TickAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Job runner housekeeping failed");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }
}
