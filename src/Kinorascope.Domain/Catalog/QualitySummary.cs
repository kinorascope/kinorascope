using Kinorascope.Domain.Analysis;
using Kinorascope.Domain.Common;

namespace Kinorascope.Domain.Catalog;

/// <summary>
/// Denormalised result of the current quality analysis, kept on the media item so the catalogue grid can sort and
/// filter without joins. Updated by the application whenever an analysis completes.
/// </summary>
/// <param name="AnalysisId">The analysis this summary comes from.</param>
/// <param name="FinalScore">The final score.</param>
/// <param name="Tier">The quality tier of the final score.</param>
/// <param name="IsProvisional"><see langword="true"/> when no AI verdict was part of the score.</param>
/// <param name="MetricsScore">The metrics score, when frames were captured.</param>
/// <param name="AiScore">The AI score, when assessed.</param>
/// <param name="SourceType">The AI source classification, when assessed.</param>
/// <param name="AiConfidence">The AI confidence (0–1), when assessed.</param>
/// <param name="Flags">The AI flags, when assessed.</param>
/// <param name="IsCamSuspect"><see langword="true"/> when the item is a CAM/TS suspect.</param>
/// <param name="ThumbnailPath">Thumbnail of the first sampled frame (relative to the frame store), for the catalogue grid.</param>
/// <param name="ScoredAtUtc">When the final score was computed (UTC).</param>
/// <param name="LumaMinimumLowest">Lowest per-frame minimum luma (lifted blacks in every frame when high) — AI queue signal.</param>
/// <param name="DynamicRangeMean">Mean dynamic range of the sampled frames (flat picture when low) — AI queue signal.</param>
public sealed record QualitySummary(
    QualityAnalysisId AnalysisId,
    QualityScore FinalScore,
    QualityTier Tier,
    bool IsProvisional,
    QualityScore? MetricsScore,
    QualityScore? AiScore,
    SourceType? SourceType,
    double? AiConfidence,
    QualityFlags Flags,
    bool IsCamSuspect,
    string? ThumbnailPath,
    DateTime ScoredAtUtc,
    double? LumaMinimumLowest = null,
    double? DynamicRangeMean = null)
{
    /// <summary>Builds the summary of a scored analysis.</summary>
    /// <param name="analysis">The analysis (must be scored).</param>
    /// <returns>The summary.</returns>
    public static QualitySummary From(QualityAnalysis analysis)
    {
        ArgumentNullException.ThrowIfNull(analysis);
        if (analysis.FinalScore is not { } final || analysis.Tier is not { } tier)
        {
            throw new DomainException($"Analysis {analysis.Id} has no final score yet.");
        }

        var verdict = analysis.EffectiveVerdict;
        return new QualitySummary(
            analysis.Id,
            final,
            tier,
            analysis.IsProvisional,
            analysis.MetricsScore,
            analysis.EffectiveAiScore,
            verdict?.SourceType,
            verdict?.Confidence,
            verdict?.Flags ?? QualityFlags.None,
            analysis.IsCamSuspect,
            analysis.SampledFrames.FirstOrDefault()?.ThumbnailPath,
            analysis.UpdatedAtUtc,
            analysis.MetricsEvaluation?.LumaMinimumLowest,
            analysis.MetricsEvaluation?.DynamicRangeMean);
    }
}
