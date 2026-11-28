using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Kinorascope.Application.Transcoding;

namespace Kinorascope.Desktop.Services;

/// <summary>
/// Hosts the encode queue in the desktop app: at start an encode interrupted by the last exit goes back into
/// the queue (it continues from its finished parts when the user starts the queue); on exit the running encode is stopped, its
/// unfinished part and <c>.partial.mkv</c> are removed and the finished parts kept; the analysis line of <em>Analyse &amp; suggest</em>
/// stops (the suggestions already stored stay with their entries).
/// </summary>
/// <param name="runner">The encode queue runner.</param>
/// <param name="suggestions">The analysis line.</param>
/// <param name="logger">Logger.</param>
public sealed class TranscodeQueueHostedService(TranscodeQueueRunner runner, TranscodeSuggestRunner suggestions, ILogger<TranscodeQueueHostedService> logger) : BackgroundService
{
    /// <inheritdoc />
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.WhenAll(runner.ShutdownAsync(), suggestions.ShutdownAsync()).WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            logger.LogWarning("The encode queue or the analysis line did not stop within the shutdown timeout");
        }

        await base.StopAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            var requeued = await runner.RecoverAsync(stoppingToken).ConfigureAwait(false);
            if (requeued > 0)
            {
                logger.LogInformation("{Count} interrupted encode(s) are back in the queue", requeued);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Exit during start.
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Recovering the encode queue failed");
        }
    }
}
