using Kinorascope.Domain.Common;

namespace Kinorascope.Domain.Analysis;

/// <summary>
/// One quality analysis of a media item: captured frames, technical and metrics scores, AI verdicts and the final
/// score. A new analysis supersedes the previous one (kept as history).
/// </summary>
public sealed class QualityAnalysis : AggregateRoot<QualityAnalysisId>
{
    private readonly List<FrameSample> _frames = [];
    private readonly List<AiVerdict> _aiVerdicts = [];
    private List<FrameRejection> _captureRejections = [];

    private QualityAnalysis(QualityAnalysisId id, MediaItemId mediaItemId, int frameRoll, QualityScore? technicalScore, DateTime nowUtc)
        : base(id)
    {
        MediaItemId = mediaItemId;
        FrameRoll = frameRoll;
        TechnicalScore = technicalScore;
        Status = AnalysisStatus.Pending;
        CreatedAtUtc = nowUtc;
        UpdatedAtUtc = nowUtc;
    }

    /// <summary>Constructor used only by the persistence layer.</summary>
    private QualityAnalysis()
    {
    }

    /// <summary>Gets the analysed media item.</summary>
    public MediaItemId MediaItemId { get; private set; }

    /// <summary>Gets the roll counter that seeded the frame positions.</summary>
    public int FrameRoll { get; private set; }

    /// <summary>Gets the lifecycle status.</summary>
    public AnalysisStatus Status { get; private set; }

    /// <summary>Gets the captured frames.</summary>
    public IReadOnlyList<FrameSample> Frames => _frames;

    /// <summary>Gets the AI verdicts (first opinion and second opinions).</summary>
    public IReadOnlyList<AiVerdict> AiVerdicts => _aiVerdicts;

    /// <summary>Gets the technical score at the time of the analysis.</summary>
    public QualityScore? TechnicalScore { get; private set; }

    /// <summary>Gets the metrics score from the captured frames.</summary>
    public QualityScore? MetricsScore { get; private set; }

    /// <summary>Gets the final score, once computed.</summary>
    public QualityScore? FinalScore { get; private set; }

    /// <summary>Gets the tier of the final score.</summary>
    public QualityTier? Tier { get; private set; }

    /// <summary>Gets a value indicating whether the final score was computed without an AI verdict.</summary>
    public bool IsProvisional { get; private set; }

    /// <summary>Gets a value indicating whether the item is a CAM/TS suspect.</summary>
    public bool IsCamSuspect { get; private set; }

    /// <summary>Gets the capture attempts that were not used (black/white frames, decode artefacts, failures).</summary>
    public IReadOnlyList<FrameRejection> CaptureRejections => _captureRejections;

    /// <summary>Gets the evaluated local metrics (aggregates, partial scores, policy version).</summary>
    public MetricsEvaluation? MetricsEvaluation { get; private set; }

    /// <summary>Gets how the current final score came about (inputs, weights, blend, cap).</summary>
    public ScoreBreakdown? ScoreBreakdown { get; private set; }

    /// <summary>Gets the reason of a failed analysis.</summary>
    public string? FailureReason { get; private set; }

    /// <summary>Gets when the analysis was created (UTC).</summary>
    public DateTime CreatedAtUtc { get; private set; }

    /// <summary>Gets when the analysis last changed (UTC).</summary>
    public DateTime UpdatedAtUtc { get; private set; }

    /// <summary>Gets the sampled frames (native crops excluded) in index order.</summary>
    public IEnumerable<FrameSample> SampledFrames => _frames.Where(f => f.Kind == FrameKind.Sampled).OrderBy(f => f.Index);

    /// <summary>
    /// Gets the verdicts the score is chosen from: those of the strongest model with the prompt version of its newest verdict
    /// (empty without a verdict).
    /// </summary>
    public IReadOnlyList<AiVerdict> EffectiveVerdictGroup
    {
        get
        {
            if (_aiVerdicts.Count == 0)
            {
                return [];
            }

            var rank = _aiVerdicts.Max(v => v.ModelRank);
            var strongest = _aiVerdicts.Where(v => v.ModelRank == rank).ToList();
            var version = strongest.OrderByDescending(v => v.AssessedAtUtc).First().PromptVersion;
            return [.. strongest.Where(v => v.PromptVersion == version)];
        }
    }

    /// <summary>
    /// Gets the verdict used for scoring (its source, confidence and flags): of <see cref="EffectiveVerdictGroup"/> the one in the middle by
    /// score — with an even number the newer of the two in the middle; the score itself is <see cref="EffectiveAiScore"/>. Asking the same
    /// model again with the same question settles the score instead of replacing it: the same frames get answers a few tenths apart
    /// (7.5, 8.4, 8.5, 8.6, 8.5, 8.5 in a row).
    /// </summary>
    public AiVerdict? EffectiveVerdict
    {
        get
        {
            var group = EffectiveVerdictGroup;
            if (group.Count == 0)
            {
                return null;
            }

            var byScore = group.OrderBy(v => v.Score.Tenths).ThenBy(v => v.AssessedAtUtc).ToList();
            var middle = byScore.Count / 2;
            return byScore.Count % 2 == 1
                ? byScore[middle]
                : new[] { byScore[middle - 1], byScore[middle] }.MaxBy(v => v.AssessedAtUtc);
        }
    }

    /// <summary>
    /// Gets the AI score used for scoring: the median of <see cref="EffectiveVerdictGroup"/>'s scores — with an even number the mean of the
    /// two in the middle, to a tenth (halves up), so a second answer no longer replaces the first (8.3 and 8.8 → 8.6).
    /// </summary>
    public QualityScore? EffectiveAiScore
    {
        get
        {
            var tenths = EffectiveVerdictGroup.Select(v => v.Score.Tenths).Order().ToList();
            if (tenths.Count == 0)
            {
                return null;
            }

            var middle = tenths.Count / 2;
            return tenths.Count % 2 == 1
                ? QualityScore.FromTenths(tenths[middle])
                : QualityScore.FromTenths((int)Math.Round((tenths[middle - 1] + tenths[middle]) / 2.0, MidpointRounding.AwayFromZero));
        }
    }

    /// <summary>Starts a new analysis.</summary>
    /// <param name="mediaItemId">The analysed item.</param>
    /// <param name="frameRoll">Roll counter for the frame positions.</param>
    /// <param name="technicalScore">The item's current technical score.</param>
    /// <param name="nowUtc">Current time (UTC).</param>
    /// <returns>The analysis.</returns>
    public static QualityAnalysis Start(MediaItemId mediaItemId, int frameRoll, QualityScore? technicalScore, DateTime nowUtc) =>
        new(QualityAnalysisId.New(), mediaItemId, Guard.InRange(frameRoll, 0, int.MaxValue, nameof(frameRoll)),
            technicalScore, Guard.Utc(nowUtc, nameof(nowUtc)));

    /// <summary>Adds a captured frame (only before the frames are marked as captured).</summary>
    /// <param name="frame">The frame.</param>
    public void AddFrame(FrameSample frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        EnsureStatus(AnalysisStatus.Pending);
        if (_frames.Any(f => f.Kind == frame.Kind && f.Index == frame.Index))
        {
            throw new DomainException($"Frame {frame.Kind} #{frame.Index} already exists in analysis {Id}.");
        }

        _frames.Add(frame);
    }

    /// <summary>
    /// Adds a native crop to an analysis whose frames are already captured (an analysis made with fewer crops than asked for now gets
    /// the missing ones before it is assessed again; its sampled frames stay as they are).
    /// </summary>
    /// <param name="crop">The crop.</param>
    /// <param name="nowUtc">Current time (UTC).</param>
    public void AddNativeCrop(FrameSample crop, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(crop);
        if (crop.Kind != FrameKind.NativeCrop)
        {
            throw new DomainException($"Only a native crop can be added to analysis {Id} after its capture.");
        }

        if (Status == AnalysisStatus.Pending)
        {
            AddFrame(crop);
            return;
        }

        if (Status is not (AnalysisStatus.FramesCaptured or AnalysisStatus.Completed))
        {
            throw new DomainException($"Analysis {Id} is {Status}: no crop can be added.");
        }

        if (_frames.Any(f => f.Kind == crop.Kind && f.Index == crop.Index))
        {
            throw new DomainException($"Frame {crop.Kind} #{crop.Index} already exists in analysis {Id}.");
        }

        _frames.Add(crop);
        UpdatedAtUtc = Guard.Utc(nowUtc, nameof(nowUtc));
    }

    /// <summary>Gets the native crops in index order.</summary>
    public IEnumerable<FrameSample> NativeCrops => _frames.Where(f => f.Kind == FrameKind.NativeCrop).OrderBy(f => f.Index);

    /// <summary>Records a capture attempt that was not used (only while frames are being captured).</summary>
    /// <param name="rejection">The rejected attempt.</param>
    public void RecordRejection(FrameRejection rejection)
    {
        ArgumentNullException.ThrowIfNull(rejection);
        EnsureStatus(AnalysisStatus.Pending);
        _captureRejections = [.. _captureRejections, rejection];
    }

    /// <summary>Marks frame capture as finished and stores the evaluated local metrics.</summary>
    /// <param name="metrics">The metrics evaluation of the sampled frames, or <see langword="null"/> when none is available.</param>
    /// <param name="nowUtc">Current time (UTC).</param>
    public void MarkFramesCaptured(MetricsEvaluation? metrics, DateTime nowUtc)
    {
        EnsureStatus(AnalysisStatus.Pending);
        if (!_frames.Any(f => f.Kind == FrameKind.Sampled))
        {
            throw new DomainException("At least one sampled frame is required.");
        }

        MetricsEvaluation = metrics;
        MetricsScore = metrics?.ToQualityScore();
        Status = AnalysisStatus.FramesCaptured;
        UpdatedAtUtc = Guard.Utc(nowUtc, nameof(nowUtc));
    }

    /// <summary>
    /// Replaces the metrics evaluation (rescore after a policy change). Only for analyses with captured frames; the final
    /// score is recomputed by the next <see cref="Score"/> call.
    /// </summary>
    /// <param name="metrics">The new evaluation.</param>
    public void ReevaluateMetrics(MetricsEvaluation? metrics)
    {
        if (Status is not (AnalysisStatus.FramesCaptured or AnalysisStatus.Completed))
        {
            throw new DomainException($"Analysis {Id} has no captured frames to evaluate (status {Status}).");
        }

        MetricsEvaluation = metrics;
        MetricsScore = metrics?.ToQualityScore();
    }

    /// <summary>Adds an AI verdict (frames must be captured).</summary>
    /// <param name="verdict">The verdict.</param>
    /// <param name="nowUtc">Current time (UTC).</param>
    public void RecordAiVerdict(AiVerdict verdict, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(verdict);
        if (Status is not (AnalysisStatus.FramesCaptured or AnalysisStatus.Completed))
        {
            throw new DomainException($"AI verdicts need captured frames (analysis {Id} is {Status}).");
        }

        _aiVerdicts.Add(verdict);
        UpdatedAtUtc = Guard.Utc(nowUtc, nameof(nowUtc));
    }

    /// <summary>Updates the technical score (e.g. after a re-probe) before rescoring.</summary>
    /// <param name="technicalScore">The technical score.</param>
    public void UpdateTechnicalScore(QualityScore? technicalScore) => TechnicalScore = technicalScore;

    /// <summary>Computes (or recomputes) the final score with the given policy and weights.</summary>
    /// <param name="policy">The scoring policy.</param>
    /// <param name="weights">The library weights.</param>
    /// <param name="nowUtc">Current time (UTC).</param>
    /// <returns>The scoring result, or <see langword="null"/> when nothing could be scored.</returns>
    public ScoringResult? Score(ScoringPolicy policy, ScoringWeights weights, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(policy);
        if (Status is not (AnalysisStatus.FramesCaptured or AnalysisStatus.Completed))
        {
            throw new DomainException($"Analysis {Id} cannot be scored in status {Status}.");
        }

        var result = policy.Compute(TechnicalScore, MetricsScore, EffectiveVerdict, weights, EffectiveAiScore);
        if (result is null)
        {
            return null;
        }

        FinalScore = result.FinalScore;
        ScoreBreakdown = result.Breakdown;
        Tier = result.Tier;
        IsProvisional = result.IsProvisional;
        IsCamSuspect = result.IsCamSuspect;
        Status = AnalysisStatus.Completed;
        UpdatedAtUtc = Guard.Utc(nowUtc, nameof(nowUtc));
        return result;
    }

    /// <summary>Marks the analysis as failed.</summary>
    /// <param name="reason">Why it failed.</param>
    /// <param name="nowUtc">Current time (UTC).</param>
    public void Fail(string reason, DateTime nowUtc)
    {
        FailureReason = Guard.NotBlank(reason, nameof(reason));
        Status = AnalysisStatus.Failed;
        UpdatedAtUtc = Guard.Utc(nowUtc, nameof(nowUtc));
    }

    /// <summary>Marks the analysis as replaced by a newer one.</summary>
    /// <param name="nowUtc">Current time (UTC).</param>
    public void Supersede(DateTime nowUtc)
    {
        Status = AnalysisStatus.Superseded;
        UpdatedAtUtc = Guard.Utc(nowUtc, nameof(nowUtc));
    }

    private void EnsureStatus(AnalysisStatus expected)
    {
        if (Status != expected)
        {
            throw new DomainException($"Analysis {Id} is {Status}, expected {expected}.");
        }
    }
}
