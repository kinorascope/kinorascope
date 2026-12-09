using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Kinorascope.Application.Abstractions;
using Kinorascope.Application.Catalog;
using Kinorascope.Application.Settings;
using Kinorascope.Domain.Analysis;
using Kinorascope.Domain.Common;

namespace Kinorascope.Application.Analysis;

/// <summary>
/// Analyses a selection sequentially: capture and/or AI assessment (used by the UI selection actions, the probe
/// console and Phase 3.6 / 4.8 real runs; the resumable job pipeline arrives in Phase 5).
/// </summary>
/// <param name="ItemIds">Items in processing order.</param>
/// <param name="Capture">Capture frames (keeps existing frames unless <paramref name="ReRoll"/>).</param>
/// <param name="Assess">Run the AI assessment.</param>
/// <param name="ReRoll">Capture new random positions.</param>
/// <param name="SkipAssessed">Skip items that already have an AI verdict.</param>
/// <param name="ModelOverride">Model alias override.</param>
/// <param name="PreciseMode">
/// Precise mode (default off): CAM/TS verdicts and verdicts with low confidence get an automatic second
/// opinion from the precise model.
/// </param>
/// <param name="SecondOpinion">Assess as a second opinion (precise model unless overridden), also for assessed items.</param>
/// <param name="DeleteEarlier">With <paramref name="ReRoll"/>: delete each item's earlier analyses and AI verdicts once its new frames are stored.</param>
public sealed record AnalyzeItemsCommand(
    IReadOnlyList<MediaItemId> ItemIds,
    bool Capture,
    bool Assess,
    bool ReRoll = false,
    bool SkipAssessed = true,
    string? ModelOverride = null,
    bool PreciseMode = false,
    bool SecondOpinion = false,
    bool DeleteEarlier = false);

/// <summary>Progress of a batch.</summary>
/// <param name="Processed">Items processed.</param>
/// <param name="Total">Items in the batch.</param>
/// <param name="CurrentItem">Item in progress.</param>
/// <param name="LastResult">Short text of the last result.</param>
public sealed record BatchProgress(int Processed, int Total, string? CurrentItem, string? LastResult);

/// <summary>Summary of a batch.</summary>
/// <param name="Processed">Items processed.</param>
/// <param name="Captured">Items with newly captured frames.</param>
/// <param name="Assessed">Items with a new AI verdict.</param>
/// <param name="Escalated">Items that got an automatic Precise-mode second opinion.</param>
/// <param name="Skipped">Items skipped.</param>
/// <param name="Failed">Items that failed.</param>
/// <param name="StoppedByQuota"><see langword="true"/> when the Quota Guard stopped the batch.</param>
/// <param name="ResumeAtUtc">When AI work may resume.</param>
/// <param name="Duration">Wall-clock duration.</param>
/// <param name="ClaudeNotConnected"><see langword="true"/> when the batch stopped because the Claude CLI is missing or signed out.</param>
public sealed record BatchReport(
    int Processed, int Captured, int Assessed, int Escalated, int Skipped, int Failed, bool StoppedByQuota, DateTime? ResumeAtUtc, TimeSpan Duration,
    bool ClaudeNotConnected = false);

/// <summary>Handles <see cref="AnalyzeItemsCommand"/>.</summary>
public sealed class AnalyzeItemsHandler(
    IMediaItemRepository items,
    CaptureFramesHandler captureHandler,
    AssessQualityHandler assessHandler,
    IUnitOfWork unitOfWork,
    ISettingsStore settings,
    ILogger<AnalyzeItemsHandler> logger)
{
    /// <summary>Runs the batch.</summary>
    /// <param name="command">The command.</param>
    /// <param name="progress">Progress receiver.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The summary.</returns>
    public async Task<BatchReport> HandleAsync(AnalyzeItemsCommand command, IProgress<BatchProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var stopwatch = Stopwatch.StartNew();
        int processed = 0, captured = 0, assessed = 0, escalated = 0, skipped = 0, failed = 0;

        foreach (var itemId in command.ItemIds)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var item = await items.GetAsync(itemId, cancellationToken).ConfigureAwait(false);
            var title = item?.Title.DisplayTitle ?? itemId.ToString();
            progress?.Report(new BatchProgress(processed, command.ItemIds.Count, title, null));
            string? lastResult = null;

            try
            {
                if (item is null)
                {
                    skipped++;
                    lastResult = "not found";
                }
                else
                {
                    if (command.Capture)
                    {
                        var capture = await captureHandler.HandleAsync(new CaptureFramesCommand(itemId, command.ReRoll, command.ReRoll && command.DeleteEarlier), cancellationToken).ConfigureAwait(false);
                        if (capture.IsFailure)
                        {
                            failed++;
                            lastResult = capture.Error!.Message;
                            continue;
                        }

                        if (!capture.Value.ReusedExisting)
                        {
                            captured++;
                        }

                        lastResult = capture.Value.ReusedExisting
                            ? $"frames {capture.Value.FramesCaptured} (reused)"
                            : $"frames {capture.Value.FramesCaptured}, provisional {capture.Value.Score?.FinalScore}";
                    }

                    if (command.Assess)
                    {
                        if (command.SkipAssessed && !command.SecondOpinion && item.Quality?.AiScore is not null)
                        {
                            skipped++;
                            lastResult = "already assessed";
                        }
                        else
                        {
                            var assessment = await assessHandler.HandleAsync(
                                new AssessQualityCommand(itemId, command.ModelOverride, command.SecondOpinion), cancellationToken).ConfigureAwait(false);
                            if (assessment.IsFailure)
                            {
                                failed++;
                                lastResult = assessment.Error!.Message;
                            }
                            else if (assessment.Value.Failure == AiFailureKind.QuotaLimitReached)
                            {
                                logger.LogInformation("Batch stopped by the Quota Guard after {Processed} items: {Reason}", processed, assessment.Value.ErrorMessage);
                                return new BatchReport(processed, captured, assessed, escalated, skipped, failed, true, assessment.Value.RetryAfterUtc, stopwatch.Elapsed);
                            }
                            else if (assessment.Value.Failure == AiFailureKind.ProviderUnavailable)
                            {
                                // Without Claude every further item would fail the same way.
                                logger.LogWarning("Batch stopped after {Processed} items: Claude is not connected ({Reason})", processed, assessment.Value.ErrorMessage);
                                return new BatchReport(processed, captured, assessed, escalated, skipped, failed, false, null, stopwatch.Elapsed, ClaudeNotConnected: true);
                            }
                            else if (assessment.Value.IsSuccess)
                            {
                                assessed++;
                                var v = assessment.Value.Verdict!;
                                lastResult = $"AI {v.Score:0.0} {v.SourceType} ({v.Confidence:0.00}) → final {assessment.Value.Score?.FinalScore}";
                                if (command.PreciseMode && PreciseModePolicy.ShouldEscalate(v.SourceType, v.Confidence, command.SecondOpinion, settings.Current.Claude.PreciseConfidenceThreshold))
                                {
                                    unitOfWork.ClearTracking();
                                    var second = await assessHandler.HandleAsync(new AssessQualityCommand(itemId, IsSecondOpinion: true), cancellationToken).ConfigureAwait(false);
                                    if (second.IsSuccess && second.Value.IsSuccess)
                                    {
                                        escalated++;
                                        var p = second.Value.Verdict!;
                                        lastResult += $"; precise {p.Score:0.0} {p.SourceType} ({p.Confidence:0.00}) → final {second.Value.Score?.FinalScore}";
                                    }
                                    else if (second.IsSuccess && second.Value.Failure == AiFailureKind.QuotaLimitReached)
                                    {
                                        // The item itself was assessed; only its second opinion waits for the quota.
                                        logger.LogInformation("Batch stopped by the Quota Guard during a second opinion: {Reason}", second.Value.ErrorMessage);
                                        lastResult += "; precise postponed (quota)";
                                        return new BatchReport(processed + 1, captured, assessed, escalated, skipped, failed, true, second.Value.RetryAfterUtc, stopwatch.Elapsed);
                                    }
                                    else
                                    {
                                        lastResult += $"; precise failed: {(second.IsSuccess ? second.Value.ErrorMessage : second.Error!.Message)}";
                                    }
                                }
                            }
                            else
                            {
                                failed++;
                                lastResult = $"{assessment.Value.Failure}: {assessment.Value.ErrorMessage}";
                            }
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // One broken item must not end a batch of thousands; the error is logged and counted.
                failed++;
                lastResult = $"error: {ex.GetBaseException().Message}";
                logger.LogError(ex, "Analysis of {Title} failed", title);
            }
            finally
            {
                processed++;
                unitOfWork.ClearTracking();
                progress?.Report(new BatchProgress(processed, command.ItemIds.Count, title, lastResult));
            }
        }

        return new BatchReport(processed, captured, assessed, escalated, skipped, failed, false, null, stopwatch.Elapsed);
    }
}
