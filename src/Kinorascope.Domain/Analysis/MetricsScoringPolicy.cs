using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Common;

namespace Kinorascope.Domain.Analysis;

/// <summary>
/// The evaluated local metrics of one analysis: the per-item aggregates of the sampled frames, the partial
/// scores and penalties that produced the metrics score, and the policy version — stored with the analysis so later
/// calibration can see exactly how a score came about.
/// </summary>
/// <param name="Score">The metrics score (0.0–10.0, unrounded; <see cref="ToQualityScore"/> rounds to one decimal).</param>
/// <param name="FrameCount">Number of sampled frames used.</param>
/// <param name="BlockinessMean">Mean <c>blockdetect</c> value.</param>
/// <param name="BlurMean">Mean <c>blurdetect</c> value.</param>
/// <param name="LumaMinimumMean">Mean of the per-frame minimum luma (0–255).</param>
/// <param name="LumaMinimumLowest">Lowest per-frame minimum luma — high when the blacks are lifted in <em>every</em> frame.</param>
/// <param name="DynamicRangeMean">Mean of (YMAX − YMIN).</param>
/// <param name="SaturationMean">Mean saturation (recorded, not scored — black-and-white films).</param>
/// <param name="BlockScore">Partial score from blockiness (0–10).</param>
/// <param name="BlurScore">Partial score from blur (0–10).</param>
/// <param name="LiftedBlacksPenalty">Penalty applied for lifted blacks (0 or 1).</param>
/// <param name="FlatRangePenalty">Penalty applied for a flat, low-contrast picture (0 or 1).</param>
/// <param name="PolicyVersion">Version of the policy that produced the values.</param>
public sealed record MetricsEvaluation(
    double Score,
    int FrameCount,
    double BlockinessMean,
    double BlurMean,
    double LumaMinimumMean,
    double LumaMinimumLowest,
    double DynamicRangeMean,
    double SaturationMean,
    double BlockScore,
    double BlurScore,
    double LiftedBlacksPenalty,
    double FlatRangePenalty,
    string PolicyVersion)
{
    /// <summary>Returns the score as a <see cref="QualityScore"/> (rounded to one decimal).</summary>
    /// <returns>The score.</returns>
    public QualityScore ToQualityScore() => QualityScore.Clamp(Score);
}

/// <summary>
/// Turns local FFmpeg frame metrics into a 0.0–10.0 metrics score. The metrics are weak, uncalibrated
/// signals (<c>block</c> discriminates better than <c>blur</c>); the thresholds are initial values.
/// Calibration against the AI verdicts: the score does not predict the AI verdict of ordinary SD rips,
/// so it weighs little and its signals mainly order the AI queue. Saturation is deliberately not
/// penalised because black-and-white films would be misjudged.
/// </summary>
public sealed class MetricsScoringPolicy
{
    /// <summary>The version recorded with every evaluation; bump it when thresholds or the formula change.</summary>
    public const string Version = "metrics-v1";

    /// <summary>Mean minimum luma above which every frame counts as having lifted blacks.</summary>
    public const double LiftedBlacksThreshold = 30;

    /// <summary>Mean dynamic range below which the picture counts as flat.</summary>
    public const double FlatRangeThreshold = 120;

    /// <summary>Gets the default policy.</summary>
    public static MetricsScoringPolicy Default { get; } = new();

    /// <summary>Computes the metrics score from the sampled frames of an item.</summary>
    /// <param name="frames">Metrics of the sampled frames (native crops excluded).</param>
    /// <param name="resolution">Resolution class of the source.</param>
    /// <returns>The score, or <see langword="null"/> when no frames are available.</returns>
    public QualityScore? Score(IReadOnlyCollection<FrameMetrics> frames, ResolutionClass resolution) =>
        Evaluate(frames, resolution)?.ToQualityScore();

    /// <summary>Evaluates the sampled frames: aggregates, partial scores, penalties and the metrics score.</summary>
    /// <param name="frames">Metrics of the sampled frames (native crops excluded).</param>
    /// <param name="resolution">Resolution class of the source.</param>
    /// <returns>The evaluation, or <see langword="null"/> when no frames are available.</returns>
    public MetricsEvaluation? Evaluate(IReadOnlyCollection<FrameMetrics> frames, ResolutionClass resolution)
    {
        ArgumentNullException.ThrowIfNull(frames);
        if (frames.Count == 0)
        {
            return null;
        }

        var block = frames.Average(f => f.Blockiness);
        var blur = frames.Average(f => f.Blur);
        var lumaMinimum = frames.Average(f => f.LumaMinimum);
        var dynamicRange = frames.Average(f => f.LumaMaximum - f.LumaMinimum);

        // Lower blockiness thresholds for HD material, where encoders leave fewer visible blocks.
        var (blockGood, blockBad) = resolution >= ResolutionClass.Hd720 ? (1.0, 2.2) : (1.2, 3.0);
        var blockScore = Interpolate(block, blockGood, blockBad, 10.0, 2.0);
        var blurScore = Interpolate(blur, 3.0, 8.0, 10.0, 3.0);
        var liftedBlacksPenalty = lumaMinimum > LiftedBlacksThreshold ? 1.0 : 0.0; // lifted blacks in every frame
        var flatRangePenalty = dynamicRange < FlatRangeThreshold ? 1.0 : 0.0;     // flat, low-contrast picture

        var score = (0.65 * blockScore) + (0.35 * blurScore) - liftedBlacksPenalty - flatRangePenalty;
        return new MetricsEvaluation(
            Math.Clamp(score, 0.0, 10.0),
            frames.Count,
            block,
            blur,
            lumaMinimum,
            frames.Min(f => f.LumaMinimum),
            dynamicRange,
            frames.Average(f => f.SaturationAverage),
            blockScore,
            blurScore,
            liftedBlacksPenalty,
            flatRangePenalty,
            Version);
    }

    private static double Interpolate(double value, double goodValue, double badValue, double goodScore, double badScore)
    {
        if (value <= goodValue)
        {
            return goodScore;
        }

        if (value >= badValue)
        {
            return badScore;
        }

        var fraction = (value - goodValue) / (badValue - goodValue);
        return goodScore + (fraction * (badScore - goodScore));
    }
}
