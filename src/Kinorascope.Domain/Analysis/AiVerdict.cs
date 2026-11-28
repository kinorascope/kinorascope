using Kinorascope.Domain.Common;

namespace Kinorascope.Domain.Analysis;

/// <summary>Per-frame note returned by the AI.</summary>
/// <param name="Index">1-based frame index.</param>
/// <param name="Score">Score of the frame, when given.</param>
/// <param name="Note">Short note.</param>
public sealed record FrameNote(int Index, double? Score, string Note);

/// <summary>
/// The AI's structured answer for one media item: score, source type, confidence, flags and reason.
/// Several verdicts may exist per analysis (second opinions); <see cref="QualityAnalysis.EffectiveVerdict"/> picks one.
/// </summary>
public sealed class AiVerdict : Entity<AiVerdictId>
{
    private AiVerdict(
        AiVerdictId id,
        QualityScore score,
        SourceType sourceType,
        double confidence,
        QualityFlags flags,
        string reason,
        IReadOnlyList<FrameNote> frameNotes,
        string modelId,
        string promptVersion,
        bool isSecondOpinion,
        AiUsageRecordId? usageRecordId,
        DateTime assessedAtUtc)
        : base(id)
    {
        Score = score;
        SourceType = sourceType;
        Confidence = confidence;
        Flags = flags;
        Reason = reason;
        FrameNotes = frameNotes;
        ModelId = modelId;
        PromptVersion = promptVersion;
        IsSecondOpinion = isSecondOpinion;
        UsageRecordId = usageRecordId;
        AssessedAtUtc = assessedAtUtc;
    }

    /// <summary>Constructor used only by the persistence layer.</summary>
    private AiVerdict()
    {
        Reason = string.Empty;
        FrameNotes = [];
        ModelId = string.Empty;
        PromptVersion = string.Empty;
    }

    /// <summary>Gets the AI score.</summary>
    public QualityScore Score { get; private set; }

    /// <summary>Gets the classified source.</summary>
    public SourceType SourceType { get; private set; }

    /// <summary>Gets the confidence of the classification (0–1).</summary>
    public double Confidence { get; private set; }

    /// <summary>Gets the visual flags.</summary>
    public QualityFlags Flags { get; private set; }

    /// <summary>Gets the short reason (≤ 40 words requested).</summary>
    public string Reason { get; private set; }

    /// <summary>Gets the optional per-frame notes.</summary>
    public IReadOnlyList<FrameNote> FrameNotes { get; private set; }

    /// <summary>Gets the resolved model id (e.g. <c>claude-sonnet-5-5</c>).</summary>
    public string ModelId { get; private set; }

    /// <summary>Gets the rubric/schema version used.</summary>
    public string PromptVersion { get; private set; }

    /// <summary>Gets a value indicating whether the verdict was requested as a second opinion.</summary>
    public bool IsSecondOpinion { get; private set; }

    /// <summary>Gets the usage record of the AI call, when recorded.</summary>
    public AiUsageRecordId? UsageRecordId { get; private set; }

    /// <summary>Gets when the verdict was produced (UTC).</summary>
    public DateTime AssessedAtUtc { get; private set; }

    /// <summary>
    /// Gets the relative strength of the model (higher wins when several verdicts exist):
    /// opus/fable/mythos = 3, sonnet = 2, haiku = 1, others = 0.
    /// </summary>
    public int ModelRank => RankModel(ModelId);

    /// <summary>Creates a verdict.</summary>
    /// <param name="score">AI score.</param>
    /// <param name="sourceType">Classified source.</param>
    /// <param name="confidence">Confidence 0–1.</param>
    /// <param name="flags">Visual flags.</param>
    /// <param name="reason">Short reason.</param>
    /// <param name="frameNotes">Per-frame notes.</param>
    /// <param name="modelId">Resolved model id.</param>
    /// <param name="promptVersion">Rubric/schema version.</param>
    /// <param name="isSecondOpinion">Whether this is a second opinion.</param>
    /// <param name="usageRecordId">Usage record of the call.</param>
    /// <param name="assessedAtUtc">Assessment time (UTC).</param>
    /// <returns>The verdict.</returns>
    public static AiVerdict Create(
        QualityScore score,
        SourceType sourceType,
        double confidence,
        QualityFlags flags,
        string reason,
        IEnumerable<FrameNote>? frameNotes,
        string modelId,
        string promptVersion,
        bool isSecondOpinion,
        AiUsageRecordId? usageRecordId,
        DateTime assessedAtUtc) =>
        new(
            AiVerdictId.New(),
            score,
            sourceType,
            Guard.InRange(confidence, 0.0, 1.0, nameof(confidence)),
            flags,
            reason?.Trim() ?? string.Empty,
            frameNotes?.ToList() ?? [],
            Guard.NotBlank(modelId, nameof(modelId)),
            Guard.NotBlank(promptVersion, nameof(promptVersion)),
            isSecondOpinion,
            usageRecordId,
            Guard.Utc(assessedAtUtc, nameof(assessedAtUtc)));

    /// <summary>Ranks a model id by capability (see <see cref="ModelRank"/>).</summary>
    /// <param name="modelId">Model id or alias.</param>
    /// <returns>The rank.</returns>
    public static int RankModel(string? modelId)
    {
        if (string.IsNullOrWhiteSpace(modelId))
        {
            return 0;
        }

        if (modelId.Contains("opus", StringComparison.OrdinalIgnoreCase) ||
            modelId.Contains("fable", StringComparison.OrdinalIgnoreCase) ||
            modelId.Contains("mythos", StringComparison.OrdinalIgnoreCase))
        {
            return 3;
        }

        if (modelId.Contains("sonnet", StringComparison.OrdinalIgnoreCase))
        {
            return 2;
        }

        return modelId.Contains("haiku", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
    }
}
