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
public sealed record CaptureFramesCommand(MediaItemId ItemId, bool ReRoll);

/// <summary>Result of a capture.</summary>
/// <param name="AnalysisId">The analysis holding the frames.</param>
/// <param name="FramesCaptured">Sampled frames stored.</param>
/// <param name="FramesRejected">Frames rejected (black/white/decode artefact/failed) and retried.</param>
/// <param name="Score">Provisional score.</param>
/// <param name="ReusedExisting"><see langword="true"/> when existing frames were kept.</param>
/// <param name="Duration">Wall-clock duration.</param>
public sealed record CaptureReport(
    QualityAnalysisId AnalysisId, int FramesCaptured, int FramesRejected, ScoringResult? Score, bool ReusedExisting, TimeSpan Duration);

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
        var roll = await analyses.CountAsync(item.Id, cancellationToken).ConfigureAwait(false);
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

            if (analysis.SampledFrames.Any() && captureSettings.NativeCropEnabled && item.ResolutionClass is >= ResolutionClass.Fhd1080)
            {
                await CaptureNativeCropAsync(item, library, analysis, captureSettings, cancellationToken).ConfigureAwait(false);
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

        current?.Supersede(now);
        analyses.Add(analysis);
        if (score is not null)
        {
            item.ApplyQualitySummary(QualitySummary.From(analysis), now);
        }

        await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        logger.LogInformation(
            "Captured {FrameCount} frames of {Title} in {Duration} ({Rejected} rejected); provisional score {Score}",
            analysis.SampledFrames.Count(), item.Title.DisplayTitle, stopwatch.Elapsed, rejected, score?.FinalScore);
        return Result.Success(new CaptureReport(analysis.Id, analysis.SampledFrames.Count(), rejected, score, false, stopwatch.Elapsed));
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

    private async Task CaptureNativeCropAsync(
        MediaItem item, Library library, QualityAnalysis analysis, CaptureSettings captureSettings, CancellationToken cancellationToken)
    {
        // The sharpest sampled frame (lowest blur) shows real detail best.
        var sharpest = analysis.SampledFrames.OrderBy(f => f.Metrics.Blur).First();
        var file = item.Files.First(f => f.Id == sharpest.MediaFileId);
        var source = library.ToAbsolutePath(file.RelativePath);
        var paths = frameStore.Plan(library.Id, item.Id, analysis.Id, FrameKind.NativeCrop, 1, sharpest.PartNumber, sharpest.Timestamp);

        Result<CapturedFrame> result;
        using (await diskLimiter.AcquireAsync(source, cancellationToken).ConfigureAwait(false))
        {
            result = await capture.CaptureAsync(
                new FrameCaptureRequest(source, sharpest.Timestamp, FrameKind.NativeCrop, file.TechnicalProfile!.Video, paths,
                    captureSettings.AiMaxImageEdge, captureSettings.ThumbnailWidth, captureSettings.NativeCropSize),
                cancellationToken).ConfigureAwait(false);
        }

        if (result.IsFailure)
        {
            logger.LogWarning("Native crop of {Title} failed: {Error}", item.Title.DisplayTitle, result.Error!.Message);
            analysis.RecordRejection(new FrameRejection(
                FrameKind.NativeCrop, 1, sharpest.PartNumber, sharpest.Timestamp.TotalSeconds, FrameRejectionReason.CaptureFailed, null, null,
                result.Error!.Message));
            frameStore.Delete(paths);
            return;
        }

        analysis.AddFrame(FrameSample.Create(
            FrameKind.NativeCrop, 1, file.Id, sharpest.PartNumber, sharpest.Timestamp, paths.ImageRelativePath, null,
            paths.ThumbnailRelativePath, result.Value.Width, result.Value.Height, result.Value.Metrics, result.Value.TonemapMethod, clock.UtcNow,
            result.Value.SeekMode));
    }
}
