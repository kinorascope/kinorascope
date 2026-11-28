using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Kinorascope.Application.Bitrate;
using Kinorascope.Application.Transcoding;
using Kinorascope.Domain.Common;

namespace Kinorascope.Desktop.Services;

/// <summary>
/// Bitrate &amp; sound graphs in the background: a finished encode gets its original's and its own graph measured
/// (<see cref="BitrateAfterEncode"/>, Settings → Storage), and the measurement line stops on exit.
/// </summary>
/// <param name="queue">The encode queue.</param>
/// <param name="afterEncode">The follow-up of a finished encode.</param>
/// <param name="line">The measurement line.</param>
/// <param name="logger">Logger.</param>
public sealed class BitrateHostedService(TranscodeQueueRunner queue, BitrateAfterEncode afterEncode, BitrateMeasureRunner line, ILogger<BitrateHostedService> logger) : IHostedService
{
    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        queue.Encoded += OnEncoded;
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        queue.Encoded -= OnEncoded;
        try
        {
            await line.ShutdownAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            logger.LogWarning("The bitrate measurement line did not stop within the shutdown timeout");
        }
    }

    private void OnEncoded(object? sender, TranscodeEntryId entry) => _ = afterEncode.OnEncodedAsync(entry);
}
