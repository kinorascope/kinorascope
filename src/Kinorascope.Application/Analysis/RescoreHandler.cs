using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Kinorascope.Application.Abstractions;
using Kinorascope.Application.Catalog;
using Kinorascope.Application.Jobs;
using Kinorascope.Application.Settings;
using Kinorascope.Domain.Analysis;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Common;

namespace Kinorascope.Application.Analysis;

/// <summary>
/// Recomputes technical, metrics and final scores of existing analyses with the <em>current</em> policies and library
/// weights — no file access, no AI call. Needed after a weight or policy change and
/// whenever parameters are tuned from the analysis dataset.
/// </summary>
/// <param name="LibraryId">The library, or <see langword="null"/> for all libraries.</param>
public sealed record RescoreCommand(LibraryId? LibraryId);

/// <summary>Result of a rescore.</summary>
/// <param name="Items">Items visited.</param>
/// <param name="Rescored">Items whose current analysis was rescored.</param>
/// <param name="Changed">Items whose final score changed.</param>
/// <param name="MeanAbsoluteChange">Mean absolute change of the final score over the changed items.</param>
/// <param name="Duration">Wall-clock duration.</param>
public sealed record RescoreReport(int Items, int Rescored, int Changed, double MeanAbsoluteChange, TimeSpan Duration);

/// <summary>Handles <see cref="RescoreCommand"/>.</summary>
public sealed class RescoreHandler(
    ILibraryRepository libraries,
    IMediaItemRepository items,
    IQualityAnalysisRepository analyses,
    ISettingsStore settings,
    IUnitOfWork unitOfWork,
    IClock clock,
    IJobPipelineGate pipelineGate,
    VerifiedEncodesReader verifiedEncodes,
    ILogger<RescoreHandler> logger)
{
    /// <summary>Error text when a job pipeline runs (its writes would be overwritten by the rescore batches).</summary>
    public const string JobRunningMessage = "An analysis job is running; pause it before rescoring (the rescore would overwrite its results).";

    private const int BatchSize = 200;

    /// <summary>Runs the rescore.</summary>
    /// <param name="command">The command.</param>
    /// <param name="progress">Receives the number of processed items.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The report.</returns>
    public async Task<RescoreReport> HandleAsync(RescoreCommand command, IProgress<int>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        // A job pipeline writes analyses; a rescore in parallel would save stale summaries over them.
        using var exclusive = await pipelineGate.TryHoldExclusiveAsync(cancellationToken).ConfigureAwait(false)
                              ?? throw new InvalidOperationException(JobRunningMessage);
        var stopwatch = Stopwatch.StartNew();
        var targets = command.LibraryId is { } id
            ? [await libraries.GetAsync(id, cancellationToken).ConfigureAwait(false) ?? throw new InvalidOperationException($"Library {id} does not exist.")]
            : await libraries.GetAllAsync(cancellationToken).ConfigureAwait(false);

        var scoring = settings.Current.Scoring.ToPolicy();
        var verified = await verifiedEncodes.ReadAsync(cancellationToken).ConfigureAwait(false);
        int visited = 0, rescored = 0, changed = 0;
        var totalChange = 0.0;
        foreach (var library in targets.ToList())
        {
            var weights = library.ScoringWeights;
            var libraryId = library.Id;
            var itemIds = (await items.GetByLibraryAsync(libraryId, cancellationToken).ConfigureAwait(false)).Select(i => i.Id).ToList();
            unitOfWork.ClearTracking();

            foreach (var batch in itemIds.Chunk(BatchSize))
            {
                foreach (var itemId in batch)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    visited++;
                    var item = await items.GetAsync(itemId, cancellationToken).ConfigureAwait(false);
                    if (item is null)
                    {
                        continue;
                    }

                    var now = clock.UtcNow;
                    item.RefreshTechnicalFacts(TechnicalScoringPolicy.Default, verified, now);

                    // Rescore the analysis the item's summary shows — not simply the newest one (a failed re-roll is newer but
                    // has no score), and never resurrect a summary that a scan cleared.
                    var analysis = item.Quality is { } summary
                        ? await analyses.GetAsync(summary.AnalysisId, cancellationToken).ConfigureAwait(false)
                        : null;
                    if (analysis is null || analysis.Status is not (AnalysisStatus.FramesCaptured or AnalysisStatus.Completed))
                    {
                        continue;
                    }

                    var before = analysis.FinalScore;
                    analysis.UpdateTechnicalScore(item.TechnicalScore);
                    analysis.ReevaluateMetrics(MetricsScoringPolicy.Default.Evaluate(
                        analysis.SampledFrames.Select(f => f.Metrics).ToList(), item.ResolutionClass ?? ResolutionClass.Sd));
                    var result = analysis.Score(scoring, weights, now);
                    if (result is null)
                    {
                        continue;
                    }

                    item.ApplyQualitySummary(QualitySummary.From(analysis), now);
                    rescored++;
                    if (before != result.FinalScore)
                    {
                        changed++;
                        totalChange += Math.Abs(result.FinalScore.Value - (before?.Value ?? result.FinalScore.Value));
                    }
                }

                await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                unitOfWork.ClearTracking();
                progress?.Report(visited);
            }

            logger.LogInformation("Rescored library {Library} ({Items} items)", library.Name, itemIds.Count);
        }

        var report = new RescoreReport(visited, rescored, changed, changed == 0 ? 0 : totalChange / changed, stopwatch.Elapsed);
        logger.LogInformation(
            "Rescore finished: {Items} items, {Rescored} rescored, {Changed} changed (mean |Δ| {MeanChange:0.00}) in {Duration}",
            report.Items, report.Rescored, report.Changed, report.MeanAbsoluteChange, report.Duration);
        return report;
    }
}
