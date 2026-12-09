using Microsoft.Extensions.Logging;
using Kinorascope.Application.Abstractions;
using Kinorascope.Application.Analysis;
using Kinorascope.Application.Catalog;
using Kinorascope.Application.Settings;
using Kinorascope.Application.Usage;
using Kinorascope.Domain.Analysis;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Common;
using Kinorascope.Domain.Jobs;

namespace Kinorascope.Application.Jobs;

/// <summary>Persistence of analysis jobs.</summary>
public interface IAnalysisJobRepository
{
    /// <summary>Adds a job.</summary>
    /// <param name="job">The job.</param>
    void Add(AnalysisJob job);

    /// <summary>Loads a job with its queue.</summary>
    /// <param name="id">The job id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The job, or <see langword="null"/>.</returns>
    Task<AnalysisJob?> GetAsync(AnalysisJobId id, CancellationToken cancellationToken);

    /// <summary>Loads the newest open job (pending, running or paused), if any.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The job, or <see langword="null"/>.</returns>
    Task<AnalysisJob?> GetOpenAsync(CancellationToken cancellationToken);
}

/// <summary>What a new job should cover.</summary>
/// <param name="Name">Job name.</param>
/// <param name="LibraryIds">Libraries in scope (ignored when <paramref name="ItemIds"/> is given).</param>
/// <param name="ItemIds">Explicit items (catalogue selection or filter), or <see langword="null"/>.</param>
/// <param name="Stages">Stages to run (capture and/or AI; probing happens with the capture).</param>
/// <param name="Options">Job options (skip assessed, force, Precise mode, model).</param>
/// <param name="SeriesSampling">Overrides the series sampling mode of series libraries, or <see langword="null"/> for the library setting.</param>
/// <param name="ApplySampling">
/// Apply series sampling to <paramref name="ItemIds"/> as well — set when the items are a catalogue <em>filter</em> rather than a
/// hand-picked selection (a hand-picked selection is analysed as chosen).
/// </param>
public sealed record JobRequest(
    string Name,
    IReadOnlyList<LibraryId> LibraryIds,
    IReadOnlyList<MediaItemId>? ItemIds,
    JobStages Stages,
    JobOptions Options,
    SeriesSamplingMode? SeriesSampling = null,
    bool ApplySampling = false);

/// <summary>Pre-flight summary of a job.</summary>
/// <param name="Items">Items in the queue.</param>
/// <param name="NotSampled">Series episodes left out by sampling.</param>
/// <param name="NeedCapture">Items without frames (or re-captured because of <c>ForceReanalysis</c>).</param>
/// <param name="AiCandidates">Items expected to go to the AI (decided again after the capture).</param>
/// <param name="AlreadyAssessed">Items that already have an AI verdict and are skipped by the AI stage.</param>
/// <param name="EstimatedFrameBytes">Estimated additional frame-store size.</param>
/// <param name="FiveHourCostPerItem">Estimated 5-hour utilisation per AI item (fraction).</param>
/// <param name="WeeklyCostPerItem">Estimated weekly utilisation per AI item (fraction).</param>
/// <param name="FiveHourWindowsNeeded">How many 5-hour windows the AI part needs below the ceiling.</param>
/// <param name="WeeklyPointsNeeded">Weekly utilisation the AI part adds (fraction).</param>
/// <param name="WeeklyHeadroom">What is left below the weekly ceiling (fraction; shared with the user's own use).</param>
/// <param name="EstimatedDuration">Rough wall-clock estimate (capture + AI time, quota pauses included).</param>
/// <param name="CostIsMeasured"><see langword="true"/> when the per-item cost was learned from real calls.</param>
/// <param name="WithoutFrames">Items without frames in a job without the capture stage (they are skipped, not assessed).</param>
/// <param name="ApiCostEstimateUsd">What the AI part would cost through the Anthropic API (an upper estimate from the measured tokens).</param>
public sealed record JobPlan(
    IReadOnlyList<(MediaItemId ItemId, int Priority)> Items,
    int NotSampled,
    int NeedCapture,
    int AiCandidates,
    int AlreadyAssessed,
    long EstimatedFrameBytes,
    double FiveHourCostPerItem,
    double WeeklyCostPerItem,
    double FiveHourWindowsNeeded,
    double WeeklyPointsNeeded,
    double WeeklyHeadroom,
    TimeSpan EstimatedDuration,
    bool CostIsMeasured,
    int WithoutFrames = 0,
    double ApiCostEstimateUsd = 0);

/// <summary>
/// Builds the queue of a job and its pre-flight summary: scope, series sampling, AI candidates by library AI
/// mode, queue priority and estimates of disk, quota and time.
/// </summary>
/// <param name="libraries">Libraries.</param>
/// <param name="items">Items.</param>
/// <param name="quotaGuard">The quota guard (the plan's cost).</param>
/// <param name="providers">The AI providers.</param>
/// <param name="settings">Settings (the default model of a library that follows it).</param>
/// <param name="unitOfWork">Unit of work.</param>
/// <param name="clock">Clock.</param>
public sealed class PlanJobHandler(
    ILibraryRepository libraries,
    IMediaItemRepository items,
    QuotaGuardService quotaGuard,
    AiProviders providers,
    ISettingsStore settings,
    IUnitOfWork unitOfWork,
    IClock clock)
{
    /// <summary>Fallback 5-hour cost per SD item when no calls were measured yet (0.1 %, measured).</summary>
    public const double DefaultFiveHourCostPerItem = 0.001;

    /// <summary>Fallback weekly cost per SD item (0.02 %, a conservative upper bound).</summary>
    public const double DefaultWeeklyCostPerItem = 0.0002;

    /// <summary>Average AI call duration per item including process start (measured ≈ 6.5 s).</summary>
    public static readonly TimeSpan AiTimePerItem = TimeSpan.FromSeconds(6.5);

    /// <summary>Average capture time per item (measured 0.85 s for SD; HD is slower).</summary>
    public static readonly TimeSpan CaptureTimePerSdItem = TimeSpan.FromSeconds(0.9);

    /// <summary>Plans a job.</summary>
    /// <param name="request">The request.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The plan.</returns>
    public async Task<JobPlan> HandleAsync(JobRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var allLibraries = await libraries.GetAllAsync(cancellationToken).ConfigureAwait(false);
        var candidates = new List<(MediaItem Item, Library Library)>();
        var itemFilter = request.ItemIds?.ToHashSet();
        var libraryFilter = request.LibraryIds.ToHashSet();
        foreach (var library in allLibraries.Where(l => l.IsEnabled))
        {
            if (itemFilter is null && !libraryFilter.Contains(library.Id))
            {
                continue;
            }

            var libraryItems = await items.GetByLibraryAsync(library.Id, cancellationToken).ConfigureAwait(false);
            candidates.AddRange(libraryItems
                .Where(i => i.Presence == ItemPresence.Present && i.TechnicalScore is not null)
                .Where(i => itemFilter is null || itemFilter.Contains(i.Id))
                .Select(i => (i, library)));
        }

        unitOfWork.ClearTracking();

        // Series sampling: for whole-library scopes and catalogue filters (a hand-picked selection is taken as chosen).
        var notSampled = 0;
        if (itemFilter is null || request.ApplySampling)
        {
            var kept = new List<(MediaItem Item, Library Library)>();
            foreach (var group in candidates.GroupBy(c => c.Library.Id))
            {
                var library = group.First().Library;
                if (library.Kind != LibraryKind.Series)
                {
                    kept.AddRange(group);
                    continue;
                }

                var mode = request.SeriesSampling ?? library.AnalysisPolicy.SeriesSampling;
                var selected = SeriesSamplingPolicy.Select(group.Select(c => ToEpisode(c.Item)), mode).ToHashSet();
                kept.AddRange(group.Where(c => selected.Contains(c.Item.Id)));
                notSampled += group.Count() - selected.Count;
            }

            candidates = kept;
        }

        var force = request.Options.ForceReanalysis;
        var withAi = request.Stages.HasFlag(JobStages.Ai);
        var withCapture = request.Stages.HasFlag(JobStages.Capture) || request.Stages.HasFlag(JobStages.Probe);
        int needCapture = 0, aiCandidates = 0, alreadyAssessed = 0, withoutFrames = 0;
        var apiCost = 0.0;
        long frameBytes = 0;
        var queue = new List<(MediaItemId, int)>(candidates.Count);
        var captureTime = TimeSpan.Zero;
        foreach (var (item, library) in candidates)
        {
            var quality = item.Quality;
            var needsCapture = withCapture && (force || quality is null);
            if (!withCapture && quality is null)
            {
                // No frames and no capture stage: the runner skips the item; nothing to estimate.
                withoutFrames++;
                queue.Add((item.Id, JobPriorityPolicy.Compute(library.AnalysisPolicy.Priority, AiPriorityPolicy.Rank(item.TechnicalScore, null, null, null))));
                continue;
            }

            if (needsCapture)
            {
                needCapture++;
                frameBytes += EstimatedFrameBytes(item.ResolutionClass, library.AnalysisPolicy.FramesPerItem);
                captureTime += CaptureTimePerSdItem * CaptureFactor(item.ResolutionClass);
            }

            var assessed = quality?.AiScore is not null;
            if (withAi && library.AnalysisPolicy.AiMode != AiMode.Off)
            {
                if (assessed && !force && request.Options.SkipAlreadyAssessed)
                {
                    alreadyAssessed++;
                }
                else if (library.AnalysisPolicy.AiMode == AiMode.AllItems || IsLikelySuspect(item))
                {
                    aiCandidates++;
                    apiCost += Usage.ApiModels.EstimatedCost(request.Options.ModelOverride ?? library.AnalysisPolicy.ModelOr(settings.Current.Claude.DefaultModel),
                        item.MainFile.TechnicalProfile?.Video.Height >= 720);
                }
            }

            var priority = AiPriorityPolicy.Rank(item.TechnicalScore, quality?.MetricsScore, quality?.LumaMinimumLowest, quality?.DynamicRangeMean);
            queue.Add((item.Id, JobPriorityPolicy.Compute(library.AnalysisPolicy.Priority, priority)));
        }

        var status = await quotaGuard.GetStatusAsync(cancellationToken).ConfigureAwait(false);
        var measured = status.Capacity.FiveHourCostPerItem is not null;
        var fiveHourCost = status.Capacity.FiveHourCostPerItem ?? DefaultFiveHourCostPerItem;
        var weeklyCost = status.Capacity.WeeklyCostPerItem ?? DefaultWeeklyCostPerItem;
        var policy = status.Policy;
        var aiShare = aiCandidates * fiveHourCost;
        var windows = policy.FiveHourCeiling <= 0 ? 0 : aiShare / policy.FiveHourCeiling;
        var weeklyNeeded = aiCandidates * weeklyCost;
        var headroom = status.WeeklyHeadroom(clock.UtcNow);

        // Time: capture + AI calls, plus — only when a Claude plan answers first (Claude Code) — 5-hour pauses between windows and
        // waiting for the weekly reset (each week up to the ceiling — an optimistic bound: the user's own use shares it). The API's
        // daily and monthly limits are money the user sets, not a window that refills by itself.
        var aiTime = AiTimePerItem * aiCandidates;
        var planLimited = providers.Ready().FirstOrDefault()?.Service == ServiceId.ClaudeCode;
        var pauses = planLimited ? TimeSpan.FromHours(5) * Math.Max(0, Math.Ceiling(windows) - 1) : TimeSpan.Zero;
        var weeks = !planLimited || policy.WeeklyCeiling <= 0 ? 0 : Math.Max(0, Math.Ceiling((weeklyNeeded - headroom) / policy.WeeklyCeiling));
        var duration = captureTime + aiTime + (pauses > TimeSpan.FromDays(7) * weeks ? pauses : TimeSpan.FromDays(7) * weeks);

        return new JobPlan(
            queue, notSampled, needCapture, aiCandidates, alreadyAssessed, frameBytes, fiveHourCost, weeklyCost, windows, weeklyNeeded,
            headroom, duration, measured, withoutFrames, apiCost);
    }

    /// <summary>Estimated frame-store bytes per item (5 frames + thumbnails, AI copies and a native crop for HD).</summary>
    /// <param name="resolution">Resolution class.</param>
    /// <param name="framesPerItem">Frames per item.</param>
    /// <returns>The estimate.</returns>
    public static long EstimatedFrameBytes(ResolutionClass? resolution, int framesPerItem)
    {
        // Measured: 153 KB per SD item with 5 frames; HD frames are larger and get an AI copy (+ crop for FHD/UHD).
        var perFrame = resolution switch
        {
            ResolutionClass.Uhd2160 => 900_000L,
            ResolutionClass.Fhd1080 => 420_000L,
            ResolutionClass.Hd720 => 150_000L,
            _ => 31_000L,
        };
        var crop = resolution is >= ResolutionClass.Fhd1080 ? 250_000L : 0L;
        return (perFrame * Math.Max(1, framesPerItem)) + crop;
    }

    private static double CaptureFactor(ResolutionClass? resolution) => resolution switch
    {
        ResolutionClass.Uhd2160 => 12,
        ResolutionClass.Fhd1080 => 5,
        ResolutionClass.Hd720 => 2,
        _ => 1,
    };

    private static bool IsLikelySuspect(MediaItem item)
    {
        var quality = item.Quality;
        if (item.TechnicalScore is null || item.TechnicalScore.Value.Value < AiSelectionPolicy.SuspectTechnicalThreshold || quality?.IsCamSuspect == true)
        {
            return true;
        }

        return AiPriorityPolicy.Rank(item.TechnicalScore, quality?.MetricsScore, quality?.LumaMinimumLowest, quality?.DynamicRangeMean).Signals
               != SuspicionSignals.None;
    }

    private static EpisodeCandidate ToEpisode(MediaItem item) =>
        new(item.Id, $"{item.Title.Title}|{item.Title.Year}", item.Episode?.SeasonNumber ?? 0, item.ResolutionClass, item.VideoCodec,
            item.OverallBitrate / 1000);
}

/// <summary>Creates a job from a request and its plan.</summary>
public sealed class CreateJobHandler(PlanJobHandler planner, IAnalysisJobRepository jobs, IUnitOfWork unitOfWork, IClock clock, ILogger<CreateJobHandler> logger)
{
    /// <summary>Error code when another job is still open (one job at a time).</summary>
    public const string AnotherJobOpenCode = "Job.AnotherOpen";

    /// <summary>Error code when the scope is empty.</summary>
    public const string EmptyScopeCode = "Job.Empty";

    /// <summary>Plans and stores the job (it is started by the job runner).</summary>
    /// <param name="request">The request.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The job id and its plan, or an error when the scope is empty or another job is still open.</returns>
    public async Task<Result<(AnalysisJobId JobId, JobPlan Plan)>> HandleAsync(JobRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        // One open job at a time: the runner works on the newest open job, an older one would silently wait behind it.
        var open = await jobs.GetOpenAsync(cancellationToken).ConfigureAwait(false);
        if (open is not null)
        {
            return Result.Failure<(AnalysisJobId, JobPlan)>(new Error(AnotherJobOpenCode, open.Name));
        }

        unitOfWork.ClearTracking();
        var plan = await planner.HandleAsync(request, cancellationToken).ConfigureAwait(false);
        if (plan.Items.Count == 0)
        {
            return Result.Failure<(AnalysisJobId, JobPlan)>(new Error(EmptyScopeCode, "The scope contains no items to analyse."));
        }

        // Re-check right before the insert: planning takes seconds and another create may have finished meanwhile.
        unitOfWork.ClearTracking();
        if (await jobs.GetOpenAsync(cancellationToken).ConfigureAwait(false) is { } opened)
        {
            return Result.Failure<(AnalysisJobId, JobPlan)>(new Error(AnotherJobOpenCode, opened.Name));
        }

        unitOfWork.ClearTracking();
        var job = AnalysisJob.Create(request.Name, request.Stages, request.Options, plan.Items, clock.UtcNow);
        jobs.Add(job);
        await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        logger.LogInformation("Job {JobName} created with {Count} items ({AiCandidates} AI candidates, {NotSampled} episodes not sampled)",
            request.Name, plan.Items.Count, plan.AiCandidates, plan.NotSampled);
        return Result.Success((job.Id, plan));
    }
}
