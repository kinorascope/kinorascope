namespace Kinorascope.Domain.Analysis;

/// <summary>
/// Precise mode: which verdicts of the default model are re-assessed by the precise
/// model (opus). CAM-grade verdicts are escalated because they cap the score hard; uncertain verdicts because a
/// second look is cheap compared to a wrong rank. Pure.
/// </summary>
public static class PreciseModePolicy
{
    /// <summary>
    /// Default confidence below which a verdict is escalated. 0.45: sonnet reports 0.40–0.60 for most SD
    /// rips, so 0.6 escalated ~85 % of the items; 0.45 escalates only the genuinely uncertain ones (~10 %).
    /// </summary>
    public const double DefaultConfidenceThreshold = 0.45;

    /// <summary>Returns whether a verdict should get a second opinion.</summary>
    /// <param name="sourceType">Source type of the verdict.</param>
    /// <param name="confidence">Confidence of the verdict (0–1).</param>
    /// <param name="isSecondOpinion">Whether the verdict already is a second opinion (never escalated again).</param>
    /// <param name="confidenceThreshold">Confidence threshold.</param>
    /// <returns><see langword="true"/> to escalate.</returns>
    public static bool ShouldEscalate(
        SourceType sourceType, double confidence, bool isSecondOpinion, double confidenceThreshold = DefaultConfidenceThreshold) =>
        !isSecondOpinion && (sourceType is SourceType.Cam or SourceType.Telesync || confidence < confidenceThreshold);
}
