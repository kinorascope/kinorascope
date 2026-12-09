using Kinorascope.Domain.Common;

namespace Kinorascope.Domain.Analysis;

/// <summary>
/// How a final score came about: the inputs, the weights actually used, the raw blend and an applied cap.
/// Stored with the analysis so that parameters can later be tuned from real data. All scores are plain numbers (0.0–10.0).
/// </summary>
/// <param name="PolicyVersion">Version of the scoring policy.</param>
/// <param name="IsProvisional"><see langword="true"/> when no AI verdict was used.</param>
/// <param name="TechnicalScore">Technical score input.</param>
/// <param name="MetricsScore">Metrics score input.</param>
/// <param name="AiScore">AI score input (effective verdict).</param>
/// <param name="AiSourceType">Source type of the effective verdict.</param>
/// <param name="AiConfidence">Confidence of the effective verdict.</param>
/// <param name="AiModel">Model of the effective verdict.</param>
/// <param name="AiWeight">Weight used for the AI score (0 when provisional).</param>
/// <param name="TechnicalWeight">Weight used for the technical score.</param>
/// <param name="MetricsWeight">Weight used for the metrics score.</param>
/// <param name="BlendedScore">Weighted blend before rounding and caps (missing inputs are re-weighted away).</param>
/// <param name="CapApplied">The source-type cap that lowered the score, if any.</param>
/// <param name="FinalScore">The final score.</param>
public sealed record ScoreBreakdown(
    string PolicyVersion,
    bool IsProvisional,
    double? TechnicalScore,
    double? MetricsScore,
    double? AiScore,
    SourceType? AiSourceType,
    double? AiConfidence,
    string? AiModel,
    double AiWeight,
    double TechnicalWeight,
    double MetricsWeight,
    double BlendedScore,
    double? CapApplied,
    double FinalScore);

/// <summary>Outcome of scoring one analysis.</summary>
/// <param name="FinalScore">The final score.</param>
/// <param name="Tier">The tier of the final score.</param>
/// <param name="IsProvisional"><see langword="true"/> when no AI verdict was used.</param>
/// <param name="IsCamSuspect"><see langword="true"/> when the item is a CAM/TS suspect.</param>
/// <param name="Breakdown">How the score came about.</param>
public sealed record ScoringResult(QualityScore FinalScore, QualityTier Tier, bool IsProvisional, bool IsCamSuspect, ScoreBreakdown Breakdown);

/// <summary>
/// Blends technical, metrics and AI scores into the final score with hard caps for bad sources.
/// Pure.
/// </summary>
public sealed class ScoringPolicy
{
    /// <summary>Default confidence from which an AI source classification triggers caps and the CAM-suspect flag.</summary>
    public const double DefaultCamConfidenceThreshold = 0.6;

    /// <summary>Final scores at or below this value (in tenths) mark an item as a CAM suspect.</summary>
    public const int CamSuspectScoreTenths = 30;

    /// <summary>The version recorded in every <see cref="ScoreBreakdown"/>; bump it when the formula or caps change.</summary>
    public const string Version = "scoring-v1";

    private ScoringPolicy(TierBands bands, double camConfidenceThreshold)
    {
        Bands = bands;
        CamConfidenceThreshold = camConfidenceThreshold;
    }

    /// <summary>Gets the default policy (default tier bands, confidence threshold 0.6).</summary>
    public static ScoringPolicy Default { get; } = new(TierBands.Default, DefaultCamConfidenceThreshold);

    /// <summary>Gets the tier bands.</summary>
    public TierBands Bands { get; }

    /// <summary>Gets the confidence threshold for caps and the CAM-suspect flag.</summary>
    public double CamConfidenceThreshold { get; }

    /// <summary>Creates a policy.</summary>
    /// <param name="bands">Tier bands.</param>
    /// <param name="camConfidenceThreshold">Confidence threshold (0–1).</param>
    /// <returns>The policy.</returns>
    public static ScoringPolicy Create(TierBands bands, double camConfidenceThreshold) =>
        new(bands ?? throw new ArgumentNullException(nameof(bands)),
            Guard.InRange(camConfidenceThreshold, 0.0, 1.0, nameof(camConfidenceThreshold)));

    /// <summary>Returns the score cap (in tenths) for a confident source classification, or <see langword="null"/>.</summary>
    /// <param name="sourceType">The classified source.</param>
    /// <returns>The cap in tenths.</returns>
    public static int? CapFor(SourceType sourceType) => sourceType switch
    {
        SourceType.Cam => 25,
        SourceType.Telesync => 35,
        SourceType.Screener or SourceType.Vhs => 45,
        _ => null,
    };

    /// <summary>Computes the final score.</summary>
    /// <param name="technical">Technical score, when the file was probed.</param>
    /// <param name="metrics">Metrics score, when frames were captured.</param>
    /// <param name="verdict">The effective AI verdict, when assessed.</param>
    /// <param name="weights">Library weights.</param>
    /// <param name="aiScore">The AI score to blend, when it is not the verdict's own (the median of several verdicts).</param>
    /// <returns>The result, or <see langword="null"/> when there is nothing to score.</returns>
    public ScoringResult? Compute(QualityScore? technical, QualityScore? metrics, AiVerdict? verdict, ScoringWeights weights, QualityScore? aiScore = null)
    {
        ArgumentNullException.ThrowIfNull(weights);
        if (verdict is null)
        {
            var provisional = Blend((technical, weights.ProvisionalTechnical), (metrics, weights.ProvisionalMetrics));
            if (provisional is null)
            {
                return null;
            }

            var provisionalScore = QualityScore.Clamp(provisional.Value);
            var provisionalBreakdown = new ScoreBreakdown(
                Version, true, technical?.Value, metrics?.Value, null, null, null, null,
                0, weights.ProvisionalTechnical, weights.ProvisionalMetrics, provisional.Value, null, provisionalScore.Value);
            return new ScoringResult(
                provisionalScore, Bands.Classify(provisionalScore), true, provisionalScore.Tenths <= CamSuspectScoreTenths, provisionalBreakdown);
        }

        var ai = aiScore ?? verdict.Score;
        var blended = Blend((ai, weights.Ai), (technical, weights.Technical), (metrics, weights.Metrics))!.Value;
        var final = QualityScore.Clamp(blended);
        var isConfident = verdict.Confidence >= CamConfidenceThreshold;
        double? capApplied = null;
        if (isConfident && CapFor(verdict.SourceType) is { } cap && final.Tenths > cap)
        {
            final = QualityScore.FromTenths(cap);
            capApplied = cap / 10.0;
        }

        var isCamSource = isConfident && verdict.SourceType is SourceType.Cam or SourceType.Telesync;
        var breakdown = new ScoreBreakdown(
            Version, false, technical?.Value, metrics?.Value, ai.Value, verdict.SourceType, verdict.Confidence, verdict.ModelId,
            weights.Ai, weights.Technical, weights.Metrics, blended, capApplied, final.Value);
        return new ScoringResult(final, Bands.Classify(final), false, isCamSource || final.Tenths <= CamSuspectScoreTenths, breakdown);
    }

    /// <summary>Weighted average over the available components (weights renormalised).</summary>
    private static double? Blend(params (QualityScore? Score, double Weight)[] components)
    {
        var available = components.Where(c => c.Score is not null && c.Weight > 0).ToList();
        var totalWeight = available.Sum(c => c.Weight);
        if (available.Count == 0 || totalWeight <= 0)
        {
            return null;
        }

        return available.Sum(c => c.Score!.Value.Value * c.Weight) / totalWeight;
    }
}
