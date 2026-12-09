using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Kinorascope.Application.Abstractions;
using Kinorascope.Application.Catalog;
using Kinorascope.Application.Settings;
using Kinorascope.Domain.Analysis;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Common;

namespace Kinorascope.Application.Analysis;

/// <summary>Captures frames for one item and computes the provisional score.</summary>
/// <param name="ItemId">The item.</param>
/// <param name="ReRoll">Capture new random positions even when frames exist.</param>
/// <param name="DeleteEarlier">
/// With <paramref name="ReRoll"/>: once the new frames are stored, delete every earlier analysis of the item with its frames and AI
/// verdicts (the user's <em>Re-roll frames</em>, confirmed when verdicts are lost); otherwise they stay as superseded history (a job's
/// <em>Force re-analysis</em>).
/// </param>
public sealed record CaptureFramesCommand(MediaItemId ItemId, bool ReRoll, bool DeleteEarlier = false);

/// <summary>Result of a capture.</summary>
/// <param name="AnalysisId">The analysis holding the frames.</param>
/// <param name="FramesCaptured">Sampled frames stored.</param>
/// <param name="FramesRejected">Frames rejected (black/white/decode artefact/failed) and retried.</param>
/// <param name="Score">Provisional score.</param>
/// <param name="ReusedExisting"><see langword="true"/> when existing frames were kept.</param>
/// <param name="Duration">Wall-clock duration.</param>
/// <param name="DeletedAnalyses">Earlier analyses deleted by a re-roll.</param>
/// <param name="DeletedVerdicts">AI verdicts deleted with them.</param>
public sealed record CaptureReport(
    QualityAnalysisId AnalysisId, int FramesCaptured, int FramesRejected, ScoringResult? Score, bool ReusedExisting, TimeSpan Duration,
    int DeletedAnalyses = 0, int DeletedVerdicts = 0);

/// <summary>Handles <see cref="CaptureFramesCommand"/>. Reads the media file only; images go to the frame store.</summary>
public sealed class CaptureFramesHandler(
    IMediaItemRepository items,
    ILibraryRepository libraries,
    IQualityAnalysisRepository analyses,
    IMediaProbe probe,
    IFrameCaptureService capture,
    IFrameStore frameStore,
    IDiskConcurrencyLimiter diskLimiter,
    ISettingsStore settings,
    VerifiedEncodesReader verifiedEncodes,
    IUnitOfWork unitOfWork,
    IClock clock,
    ILogger<CaptureFramesHandler> logger)
{
    /// <summary>Captures the frames.</summary>
    /// <param name="command">The command.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The report, or why nothing could be captured.</returns>
    public async Task<Result<CaptureReport>> HandleAsync(CaptureFramesCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var stopwatch = Stopwatch.StartNew();
        var item = await items.GetAsync(command.ItemId, cancellationToken).ConfigureAwait(false);
        if (item is null)
        {
            return Result.Failure<CaptureReport>(new Error("Item.NotFound", $"Item {command.ItemId} does not exist."));
        }

        if (item.Presence == ItemPresence.Missing)
        {
            return Result.Failure<CaptureReport>(new Error("Item.Missing", $"'{item.Title.DisplayTitle}' was not found by the last scan."));
        }

        var library = await libraries.GetAsync(item.LibraryId, cancellationToken).ConfigureAwait(false)
                      ?? throw new InvalidOperationException($"Library {item.LibraryId} is missing.");

        await EnsureProbedAsync(item, library, cancellationToken).ConfigureAwait(false);
        if (item.MainFile.TechnicalProfile is null)
        {
            return Result.Failure<CaptureReport>(new Error(
                "Item.NotProbed", $"'{item.Title.DisplayTitle}' could not be probed: {item.MainFile.ProbeError}"));
        }

        var current = await analyses.GetCurrentAsync(item.Id, cancellationToken).ConfigureAwait(false);
        if (!command.ReRoll && current is { Status: AnalysisStatus.FramesCaptured or AnalysisStatus.Completed } && current.SampledFrames.Any())
        {
            return Result.Success(new CaptureReport(current.Id, current.SampledFrames.Count(), 0, null, true, stopwatch.Elapsed));
        }

        var captureSettings = settings.Current.Capture;

        // The next roll follows the highest one used (earlier analyses may have been deleted by a re-roll — a count would repeat positions).
        var history = await analyses.GetHistoryAsync(item.Id, cancellationToken).ConfigureAwait(false);
        var roll = history.Count == 0 ? 0 : history.Max(a => a.FrameRoll) + 1;
        var now = clock.UtcNow;
        var analysis = QualityAnalysis.Start(item.Id, roll, item.TechnicalScore, now);
        var placementPolicy = captureSettings.ToPlacementPolicy();
        var parts = item.Files
            .Where(f => f.TechnicalProfile is not null)
            .Select(f => new PartDuration(f.Id, f.PartNumber, f.TechnicalProfile!.Duration))
            .ToList();
        var placements = placementPolicy.Place(parts, library.AnalysisPolicy.FramesPerItem, FramePlacementPolicy.SeedFor(item.Id, roll));

        var rejected = 0;
        try
        {
            foreach (var placement in placements)
            {
                rejected += await CaptureSampledFrameAsync(item, library, analysis, placement, placementPolicy, captureSettings, cancellationToken).ConfigureAwait(false);
            }

            if (analysis.SampledFrames.Any())
            {
                await CaptureMissingCropsAsync(item, library, analysis, cancellationToken).ConfigureAwait(false);
            }
        }
        catch
        {
            // Stopped (pause, exit) or failed before the analysis was saved: no record will point to these frames.
            frameStore.DeleteAnalysis(library.Id, item.Id, analysis.Id);
            throw;
        }

        if (!analysis.SampledFrames.Any())
        {
            analysis.Fail("No usable frame could be captured.", clock.UtcNow);
            analyses.Add(analysis);
            await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return Result.Failure<CaptureReport>(new Error("Capture.NoFrames", $"No usable frame could be captured for '{item.Title.DisplayTitle}'."));
        }

        var resolution = item.ResolutionClass ?? ResolutionClass.Sd;
        var metrics = MetricsScoringPolicy.Default.Evaluate(analysis.SampledFrames.Select(f => f.Metrics).ToList(), resolution);
        now = clock.UtcNow;
        analysis.MarkFramesCaptured(metrics, now);
        var score = analysis.Score(settings.Current.Scoring.ToPolicy(), library.ScoringWeights, now);

        var earlier = command.ReRoll && command.DeleteEarlier ? history.Where(a => a.Id != analysis.Id).ToList() : [];
        if (earlier.Count > 0)
        {
            foreach (var old in earlier)
            {
                analyses.Remove(old);
            }
        }
        else
        {
            current?.Supersede(now);
        }

        analyses.Add(analysis);
        if (score is not null)
        {
            item.ApplyQualitySummary(QualitySummary.From(analysis), now);
        }

        await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        var deletedVerdicts = earlier.Sum(a => a.AiVerdicts.Count);
        foreach (var old in earlier)
        {
            // Only after the database no longer points to them.
            frameStore.DeleteAnalysis(library.Id, item.Id, old.Id);
        }

        if (earlier.Count > 0)
        {
            logger.LogInformation("Re-roll of {Title} by the user: {Analyses} earlier analyses deleted with their frames and {Verdicts} AI verdicts",
                item.Title.DisplayTitle, earlier.Count, deletedVerdicts);
        }

        logger.LogInformation(
            "Captured {FrameCount} frames of {Title} in {Duration} ({Rejected} rejected); provisional score {Score}",
            analysis.SampledFrames.Count(), item.Title.DisplayTitle, stopwatch.Elapsed, rejected, score?.FinalScore);
        return Result.Success(new CaptureReport(analysis.Id, analysis.SampledFrames.Count(), rejected, score, false, stopwatch.Elapsed,
            earlier.Count, deletedVerdicts));
    }

    private async Task EnsureProbedAsync(MediaItem item, Library library, CancellationToken cancellationToken)
    {
        if (!item.NeedsProbe)
        {
            return;
        }

        foreach (var file in item.Files.Where(f => f.NeedsProbe))
        {
            var path = library.ToAbsolutePath(file.RelativePath);
            using var lease = await diskLimiter.AcquireAsync(path, cancellationToken).ConfigureAwait(false);
            var result = await probe.ProbeAsync(path, cancellationToken).ConfigureAwait(false);
            if (result.IsSuccess)
            {
                item.RecordProbe(file.Id, result.Value, clock.UtcNow);
            }
            else
            {
                item.RecordProbeFailure(file.Id, result.Error!.Message, clock.UtcNow);
            }
        }

        var verified = await verifiedEncodes.ReadAsync(cancellationToken).ConfigureAwait(false);
        item.RefreshTechnicalFacts(TechnicalScoringPolicy.Default, verified, clock.UtcNow);
    }

    /// <summary>Captures one sampled frame with retries; returns the number of rejected attempts.</summary>
    private async Task<int> CaptureSampledFrameAsync(
        MediaItem item,
        Library library,
        QualityAnalysis analysis,
        FramePlacement placement,
        FramePlacementPolicy placementPolicy,
        CaptureSettings captureSettings,
        CancellationToken cancellationToken)
    {
        var file = item.Files.First(f => f.Id == placement.FileId);
        var profile = file.TechnicalProfile!;
        var source = library.ToAbsolutePath(file.RelativePath);
        var timestamp = placement.Timestamp;
        var rejected = 0;

        for (var attempt = 0; attempt <= captureSettings.MaxRetries; attempt++)
        {
            var paths = frameStore.Plan(library.Id, item.Id, analysis.Id, FrameKind.Sampled, placement.Index, placement.PartNumber, timestamp);
            Result<CapturedFrame> result;
            using (await diskLimiter.AcquireAsync(source, cancellationToken).ConfigureAwait(false))
            {
                result = await capture.CaptureAsync(
                    new FrameCaptureRequest(source, timestamp, FrameKind.Sampled, profile.Video, paths,
                        captureSettings.AiMaxImageEdge, captureSettings.ThumbnailWidth, captureSettings.NativeCropSize),
                    cancellationToken).ConfigureAwait(false);
            }

            // Black/white frames and decode artefacts (grey residual pictures) are retried at a later position.
            var usable = result.IsSuccess &&
                         !result.Value.Metrics.IsBlack(captureSettings.BlackFrameLumaThreshold, captureSettings.BlackFrameHighlightThreshold) &&
                         result.Value.Metrics.LumaAverage <= captureSettings.WhiteFrameLumaThreshold &&
                         !result.Value.Metrics.LooksLikeDecodeArtefact();
            if (usable)
            {
                var frame = result.Value;
                analysis.AddFrame(FrameSample.Create(
                    FrameKind.Sampled, placement.Index, file.Id, placement.PartNumber, timestamp,
                    paths.ImageRelativePath, frame.AiImageCreated ? paths.AiImageRelativePath : null, paths.ThumbnailRelativePath,
                    frame.Width, frame.Height, frame.Metrics, frame.TonemapMethod, clock.UtcNow, frame.SeekMode));
                return rejected;
            }

            rejected++;
            analysis.RecordRejection(new FrameRejection(
                FrameKind.Sampled, placement.Index, placement.PartNumber, timestamp.TotalSeconds,
                RejectionReason(result, captureSettings),
                result.IsSuccess ? result.Value.Metrics : null,
                result.IsSuccess ? result.Value.SeekMode : null,
                result.IsFailure ? result.Error!.Message : null));

            // Also after a failure: a failed second (hybrid) run may leave the images of the first run behind.
            frameStore.Delete(paths);

            logger.LogDebug(
                "Frame {Index} of {Title} at {Timestamp} rejected ({Reason}); attempt {Attempt}",
                placement.Index, item.Title.DisplayTitle, timestamp,
                result.IsSuccess ? $"mean luma {result.Value.Metrics.LumaAverage:0.0}" : result.Error!.Message, attempt + 1);
            timestamp = placementPolicy.RetryTimestamp(placement, attempt + 1, profile.Duration);
        }

        logger.LogWarning("Frame {Index} of {Title} skipped after {Attempts} attempts", placement.Index, item.Title.DisplayTitle, captureSettings.MaxRetries + 1);
        return rejected;
    }

    private static FrameRejectionReason RejectionReason(Result<CapturedFrame> result, CaptureSettings captureSettings) =>
        result.IsFailure ? FrameRejectionReason.CaptureFailed
        : result.Value.Metrics.IsBlack(captureSettings.BlackFrameLumaThreshold, captureSettings.BlackFrameHighlightThreshold) ? FrameRejectionReason.Black
        : result.Value.Metrics.LumaAverage > captureSettings.WhiteFrameLumaThreshold ? FrameRejectionReason.White
        : FrameRejectionReason.DecodeArtefact;

    /// <summary>
    /// Captures the native crops an FHD / UHD analysis is still missing (Settings → Capture: on, how many): one from each of the sharpest
    /// sampled frames without a crop, placed where that frame shows the most detail (the middle when its detail cannot be measured).
    /// An analysis captured with fewer crops gets the rest before it is assessed again; its sampled frames stay.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <param name="library">Its library.</param>
    /// <param name="analysis">The analysis (frames captured, or being captured).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>How many crops were added (the caller saves).</returns>
    public async Task<int> CaptureMissingCropsAsync(MediaItem item, Library library, QualityAnalysis analysis, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(library);
        ArgumentNullException.ThrowIfNull(analysis);
        var captureSettings = settings.Current.Capture;
        if (!captureSettings.NativeCropEnabled || item.ResolutionClass is not >= ResolutionClass.Fhd1080 ||
            analysis.Status is not (AnalysisStatus.Pending or AnalysisStatus.FramesCaptured or AnalysisStatus.Completed))
        {
            return 0;
        }

        var frames = CropPlacementPolicy.FramesForMissingCrops(analysis.SampledFrames, analysis.NativeCrops, captureSettings.NativeCropCount);
        var index = analysis.NativeCrops.Select(crop => crop.Index).DefaultIfEmpty(0).Max() + 1;
        var added = 0;
        foreach (var frame in frames)
        {
            if (await CaptureCropAsync(item, library, analysis, frame, index, captureSettings, cancellationToken).ConfigureAwait(false))
            {
                index++;
                added++;
            }
        }

        return added;
    }

    private async Task<bool> CaptureCropAsync(
        MediaItem item, Library library, QualityAnalysis analysis, FrameSample frame, int index, CaptureSettings captureSettings, CancellationToken cancellationToken)
    {
        var file = item.Files.First(f => f.Id == frame.MediaFileId);
        var source = library.ToAbsolutePath(file.RelativePath);
        var cropWidth = Math.Min(captureSettings.NativeCropSize, frame.Width) / 2 * 2;
        var cropHeight = Math.Min(captureSettings.NativeCropSize, frame.Height) / 2 * 2;
        var map = await capture.MeasureDetailAsync(frameStore.ToAbsolutePath(frame.ImagePath), frame.Width, frame.Height, cancellationToken).ConfigureAwait(false);
        if (map.IsFailure)
        {
            logger.LogWarning("Detail of frame {Index} of {Title} not measured — its crop lies in the middle: {Error}",
                frame.Index, item.Title.DisplayTitle, map.Error!.Message);
        }

        var at = CropPlacementPolicy.Place(map.IsSuccess ? map.Value : null, frame.Width, frame.Height, cropWidth, cropHeight);
        var paths = frameStore.Plan(library.Id, item.Id, analysis.Id, FrameKind.NativeCrop, index, frame.PartNumber, frame.Timestamp);
        Result<CapturedFrame> result;
        using (await diskLimiter.AcquireAsync(source, cancellationToken).ConfigureAwait(false))
        {
            result = await capture.CaptureAsync(
                new FrameCaptureRequest(source, frame.Timestamp, FrameKind.NativeCrop, file.TechnicalProfile!.Video, paths,
                    captureSettings.AiMaxImageEdge, captureSettings.ThumbnailWidth, captureSettings.NativeCropSize, at),
                cancellationToken).ConfigureAwait(false);
        }

        if (result.IsFailure)
        {
            logger.LogWarning("Native crop {Index} of {Title} failed: {Error}", index, item.Title.DisplayTitle, result.Error!.Message);
            if (analysis.Status == AnalysisStatus.Pending)
            {
                analysis.RecordRejection(new FrameRejection(
                    FrameKind.NativeCrop, index, frame.PartNumber, frame.Timestamp.TotalSeconds, FrameRejectionReason.CaptureFailed, null, null,
                    result.Error!.Message));
            }

            frameStore.Delete(paths);
            return false;
        }

        analysis.AddNativeCrop(FrameSample.Create(
            FrameKind.NativeCrop, index, file.Id, frame.PartNumber, frame.Timestamp, paths.ImageRelativePath, null,
            paths.ThumbnailRelativePath, result.Value.Width, result.Value.Height, result.Value.Metrics, result.Value.TonemapMethod, clock.UtcNow,
            result.Value.SeekMode), clock.UtcNow);
        logger.LogInformation("Native crop {Index} of {Title} at {Time} from {X},{Y} of {Width}×{Height} ({How})", index, item.Title.DisplayTitle,
            frame.Timestamp, at.X, at.Y, frame.Width, frame.Height, map.IsSuccess ? "the most detail" : "the middle");
        return true;
    }
}
