using Microsoft.Extensions.Logging;
using Kinorascope.Application.Abstractions;
using Kinorascope.Application.Catalog;
using Kinorascope.Application.OnlineServices;
using Kinorascope.Application.Settings;
using Kinorascope.Application.Usage;
using Kinorascope.Domain.Analysis;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Common;
using Kinorascope.Domain.Usage;

namespace Kinorascope.Application.Analysis;

/// <summary>Asks the AI to rate one item, respecting the Quota Guard.</summary>
/// <param name="ItemId">The item.</param>
/// <param name="ModelOverride">Model alias that overrides the library policy.</param>
/// <param name="IsSecondOpinion">Re-assess with the precise model (default opus) and keep both verdicts.</param>
public sealed record AssessQualityCommand(MediaItemId ItemId, string? ModelOverride = null, bool IsSecondOpinion = false);

/// <summary>Result of an assessment.</summary>
/// <param name="Verdict">The AI verdict, when the call succeeded.</param>
/// <param name="Score">The new final score.</param>
/// <param name="Call">Accounting of the last call attempt.</param>
/// <param name="Failure">Failure kind, when it failed.</param>
/// <param name="ErrorMessage">Error message, when it failed.</param>
/// <param name="RetryAfterUtc">When to retry after a quota pause (UTC).</param>
public sealed record AssessmentReport(
    VisionVerdict? Verdict, ScoringResult? Score, AiCallReport? Call, AiFailureKind? Failure, string? ErrorMessage, DateTime? RetryAfterUtc)
{
    /// <summary>Gets a value indicating whether a verdict was recorded.</summary>
    public bool IsSuccess => Verdict is not null;
}

/// <summary>
/// Handles <see cref="AssessQualityCommand"/>: the AI providers are asked in the user's order (<see cref="AiProviders"/>) — each one only
/// when its guard allows the call (Claude Code: the plan's ceilings; the API: its spending limits, never crossed). A provider that is not
/// available or limited is skipped and the next one answers; when none can, a limit postpones the item to the earliest time one frees up
/// (<see cref="AiFailureKind.QuotaLimitReached"/>), otherwise the report says no provider is available, as without Claude — a job keeps the
/// technical score and goes on. While the user turned every AI service off (Settings → Online services) nothing is asked.
/// </summary>
public sealed class AssessQualityHandler(
    IMediaItemRepository items,
    ILibraryRepository libraries,
    IQualityAnalysisRepository analyses,
    CaptureFramesHandler captureHandler,
    AiProviders providers,
    IFrameStore frameStore,
    UsageRecorder usageRecorder,
    ISettingsStore settings,
    IUnitOfWork unitOfWork,
    IClock clock,
    ILogger<AssessQualityHandler> logger,
    OnlineServiceRegistry services)
{
    /// <summary>Runs the assessment.</summary>
    /// <param name="command">The command.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The report (failures included), or an error when the item cannot be assessed at all.</returns>
    public async Task<Result<AssessmentReport>> HandleAsync(AssessQualityCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var item = await items.GetAsync(command.ItemId, cancellationToken).ConfigureAwait(false);
        if (item is null)
        {
            return Result.Failure<AssessmentReport>(new Error("Item.NotFound", $"Item {command.ItemId} does not exist."));
        }

        var library = await libraries.GetAsync(item.LibraryId, cancellationToken).ConfigureAwait(false)
                      ?? throw new InvalidOperationException($"Library {item.LibraryId} is missing.");

        var current = await analyses.GetCurrentAsync(item.Id, cancellationToken).ConfigureAwait(false);
        if (current is null || !current.SampledFrames.Any() || current.Status is AnalysisStatus.Failed)
        {
            var captured = await captureHandler.HandleAsync(new CaptureFramesCommand(item.Id, false), cancellationToken).ConfigureAwait(false);
            if (captured.IsFailure)
            {
                return Result.Failure<AssessmentReport>(captured.Error!);
            }

            current = await analyses.GetCurrentAsync(item.Id, cancellationToken).ConfigureAwait(false)
                      ?? throw new InvalidOperationException($"Capture of {item.Id} did not create an analysis.");
        }

        if (services.State(AppFeature.AiVerdicts) == FeatureState.TurnedOff)
        {
            logger.LogInformation("Assessment of {Title} skipped: the AI service is turned off in Settings → Online services", item.Title.DisplayTitle);
            return Result.Success(new AssessmentReport(null, null, null, AiFailureKind.ProviderUnavailable, "The AI service is turned off in Settings → Online services.", null));
        }

        // An analysis captured with fewer native crops than asked for now gets the rest first (its sampled frames stay).
        if (await captureHandler.CaptureMissingCropsAsync(item, library, current, cancellationToken).ConfigureAwait(false) > 0)
        {
            await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        var claude = settings.Current.Claude;
        var model = command.ModelOverride ?? (command.IsSecondOpinion ? claude.PreciseModel : library.AnalysisPolicy.ModelOr(claude.DefaultModel));
        var purpose = command.IsSecondOpinion ? AiCallPurpose.SecondOpinion : AiCallPurpose.Assessment;
        var request = BuildRequest(item, library, current, model, claude, purpose);

        VisionAssessmentOutcome? outcome = null;
        AiUsageRecord? usageRecord = null;
        AiCallPermission? limited = null;
        string? unavailable = null;
        var answered = false;
        foreach (var provider in providers.Ready())
        {
            var permission = await providers.CheckAsync(provider.Service, request, cancellationToken).ConfigureAwait(false);
            if (!permission.IsAllowed)
            {
                logger.LogInformation("Assessment of {Title}: {Provider} not asked — {Reason}", item.Title.DisplayTitle, provider.Service, permission.Reason);
                limited = Earlier(limited, permission);
                continue;
            }

            (outcome, usageRecord) = await AskAsync(provider, request, purpose, item, claude, cancellationToken).ConfigureAwait(false);

            // A stop (pause, cancel, exit) kills the call; that is not a failure of the item — the caller re-queues it.
            if (outcome.Failure == AiFailureKind.Cancelled)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            if (outcome.Failure == AiFailureKind.ProviderUnavailable)
            {
                unavailable ??= outcome.ErrorMessage;
                logger.LogWarning("Assessment of {Title}: {Provider} is not available ({Error})", item.Title.DisplayTitle, provider.Service, outcome.ErrorMessage);
                continue;
            }

            if (outcome.Failure == AiFailureKind.QuotaLimitReached)
            {
                if (outcome.Report?.Quota is null)
                {
                    usageRecorder.Record(QuotaSnapshot.Capture(clock.UtcNow, null, null, "limit_reached", null, QuotaSnapshotSource.LimitErrorText, true));
                }

                // Resume at the reset time + the configured margin, also when the provider reported the limit itself.
                limited = Earlier(limited, new AiCallPermission(false, outcome.ErrorMessage, outcome.RetryAfterUtc?.Add(settings.Current.QuotaGuard.ToPolicy().ResumeDelay)));
                logger.LogInformation("Assessment of {Title}: {Provider} reported a limit ({Error})", item.Title.DisplayTitle, provider.Service, outcome.ErrorMessage);
                continue;
            }

            answered = true;
            break;
        }

        var now = clock.UtcNow;
        if (!answered)
        {
            await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            if (limited is not null)
            {
                logger.LogInformation("Assessment of {Title} postponed: {Reason}", item.Title.DisplayTitle, limited.Reason);
                return Result.Success(new AssessmentReport(null, null, outcome?.Report, AiFailureKind.QuotaLimitReached, limited.Reason, limited.ResumeAtUtc));
            }

            var message = unavailable ?? "No AI service is ready (Settings → Online services).";
            logger.LogWarning("AI assessment of {Title} failed: {Failure} {Error}", item.Title.DisplayTitle, AiFailureKind.ProviderUnavailable, message);
            return Result.Success(new AssessmentReport(null, null, outcome?.Report, AiFailureKind.ProviderUnavailable, message, null));
        }

        if (!outcome!.IsSuccess)
        {
            await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            logger.LogError("AI assessment of {Title} failed: {Failure} {Error}", item.Title.DisplayTitle, outcome.Failure, outcome.ErrorMessage);
            return Result.Success(new AssessmentReport(null, null, outcome.Report, outcome.Failure, outcome.ErrorMessage, outcome.RetryAfterUtc));
        }

        var answer = outcome.Verdict!;
        var verdict = AiVerdict.Create(
            QualityScore.Clamp(answer.Score),
            answer.SourceType,
            Math.Clamp(answer.Confidence, 0.0, 1.0),
            answer.Flags,
            answer.Reason,
            answer.FrameNotes,
            answer.ModelId,
            answer.PromptVersion,
            command.IsSecondOpinion,
            usageRecord?.Id,
            now);
        current.RecordAiVerdict(verdict, now);
        var score = current.Score(settings.Current.Scoring.ToPolicy(), library.ScoringWeights, now);
        if (score is not null)
        {
            item.ApplyQualitySummary(QualitySummary.From(current), now);
        }

        await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        logger.LogInformation(
            "AI verdict for {Title}: {Score} {SourceType} (confidence {Confidence:0.00}) by {Model}; final {Final} {Tier}{Suspect}",
            item.Title.DisplayTitle, verdict.Score, verdict.SourceType, verdict.Confidence, verdict.ModelId,
            score?.FinalScore, score?.Tier, score?.IsCamSuspect == true ? " — CAM suspect" : string.Empty);
        return Result.Success(new AssessmentReport(answer, score, outcome.Report, null, null, null));
    }

    /// <summary>Asks one provider, retrying passing failures; every attempt is recorded.</summary>
    private async Task<(VisionAssessmentOutcome Outcome, AiUsageRecord? Record)> AskAsync(
        IVisionQualityAssessor provider, VisionAssessmentRequest request, AiCallPurpose purpose, MediaItem item, ClaudeSettings claude, CancellationToken cancellationToken)
    {
        VisionAssessmentOutcome outcome = VisionAssessmentOutcome.Fail(AiFailureKind.ProviderError, "Not attempted.");
        AiUsageRecord? usageRecord = null;
        for (var attempt = 0; attempt <= claude.RetryCount; attempt++)
        {
            if (attempt > 0 && claude.RetryBackoffSeconds > 0)
            {
                // Back-off before a retry: transient CLI/API problems often clear within seconds.
                await Task.Delay(TimeSpan.FromSeconds(claude.RetryBackoffSeconds * attempt), cancellationToken).ConfigureAwait(false);
            }

            outcome = await provider.AssessAsync(request, cancellationToken).ConfigureAwait(false);
            if (outcome.Report is { } report)
            {
                usageRecord = usageRecorder.Record(report, purpose, provider.PromptVersion, item.Id, outcome.IsSuccess, outcome.ErrorMessage);
            }

            if (outcome.IsSuccess || !IsRetryable(outcome.Failure))
            {
                break;
            }

            logger.LogWarning("AI assessment of {Title} by {Provider} failed ({Failure}: {Error}); attempt {Attempt}",
                item.Title.DisplayTitle, provider.Service, outcome.Failure, outcome.ErrorMessage, attempt + 1);
        }

        return (outcome, usageRecord);
    }

    /// <summary>The limit that frees up first (one without a known time counts as later).</summary>
    private static AiCallPermission Earlier(AiCallPermission? known, AiCallPermission next) =>
        known is null ? next
        : next.ResumeAtUtc is null ? known
        : known.ResumeAtUtc is null || next.ResumeAtUtc < known.ResumeAtUtc ? next
        : known;

    private static bool IsRetryable(AiFailureKind? failure) =>
        failure is AiFailureKind.Timeout or AiFailureKind.ProviderError or AiFailureKind.InvalidOutput;

    private VisionAssessmentRequest BuildRequest(
        MediaItem item, Library library, QualityAnalysis analysis, string model, ClaudeSettings claude, AiCallPurpose purpose)
    {
        var images = analysis.SampledFrames
            .Select(f => new VisionImage(frameStore.ToAbsolutePath(f.ImageForAi), f.Kind, f.Index, f.Timestamp))
            .Concat(analysis.Frames.Where(f => f.Kind == FrameKind.NativeCrop).OrderBy(f => f.Index)
                .Select(f => new VisionImage(frameStore.ToAbsolutePath(f.ImagePath), f.Kind, f.Index, f.Timestamp)))
            .ToList();

        var profile = item.MainFile.TechnicalProfile!;
        var includeTitle = claude.IncludeTitleAndYear && item.Title.IsRecognised;
        var title = item.Kind == MediaItemKind.Episode && item.Episode is { } episode
            ? $"{item.Title.Title} {episode.Code}".Trim()
            : item.Title.Title;

        var metadata = new VisionMetadata(
            includeTitle ? title : null,
            includeTitle ? item.Title.Year : null,
            library.Kind,
            profile.Container,
            profile.Video.Codec,
            profile.Video.Width,
            profile.Video.Height,
            profile.Video.FrameRate,
            profile.OverallBitrate / 1000,
            profile.BitsPerPixel,
            item.DurationSeconds / 60.0,
            profile.Video.HdrFormat,
            analysis.Frames.Any(f => f.TonemapMethod is TonemapMethod.ZscaleHable or TonemapMethod.Libplacebo),
            item.Files.Count);

        return new VisionAssessmentRequest(item.Id, model, claude.Effort, images, metadata, purpose, analysis.Id);
    }
}
