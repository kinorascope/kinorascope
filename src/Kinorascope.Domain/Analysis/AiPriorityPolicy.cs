using Kinorascope.Domain.Common;

namespace Kinorascope.Domain.Analysis;

/// <summary>Why an item is suspicious, for the AI queue order.</summary>
[Flags]
public enum SuspicionSignals
{
    /// <summary>No signal.</summary>
    None = 0,

    /// <summary>Lifted, greyish blacks in every sampled frame (CAM / analog capture tell-tale).</summary>
    LiftedBlacksEverywhere = 1 << 0,

    /// <summary>Flat, low-contrast picture.</summary>
    FlatDynamicRange = 1 << 1,

    /// <summary>Low metrics score (heavy blocking/blur).</summary>
    LowMetricsScore = 1 << 2,

    /// <summary>Low technical score (low resolution, old codec, starved bitrate).</summary>
    LowTechnicalScore = 1 << 3,
}

/// <summary>Priority of an item in the AI queue.</summary>
/// <param name="Suspicion">Suspicion points (higher = sent to the AI earlier).</param>
/// <param name="Signals">The signals that contributed.</param>
/// <param name="TechnicalScore">Technical score used as the tie-breaker (lower first).</param>
public sealed record AiPriority(double Suspicion, SuspicionSignals Signals, double TechnicalScore);

/// <summary>
/// Orders the AI queue by suspicion: items whose local signals look like a
/// CAM/analog source go first, then the lowest technical scores. The quota per week is limited (≈ 1.5–3 weeks for the whole
/// DivX library), so the order decides whether the bad copies are found in the first hour or in week two. Pure; the point
/// values are an initial heuristic (<see cref="Version"/>) to be tuned with the analysis dataset.
/// </summary>
public static class AiPriorityPolicy
{
    /// <summary>The policy version (recorded in exports; bump on change).</summary>
    public const string Version = "priority-v1";

    /// <summary>Lowest per-frame minimum luma from which the blacks count as lifted in every frame.</summary>
    public const double LiftedBlacksEverywhereThreshold = 32;

    /// <summary>Metrics score at or below which the metrics count as low.</summary>
    public const double LowMetricsThreshold = 4.0;

    /// <summary>Technical score at or below which the technical score counts as low.</summary>
    public const double LowTechnicalThreshold = 3.5;

    /// <summary>Computes the priority of one item from its metrics evaluation.</summary>
    /// <param name="technicalScore">Technical score (missing = neutral 5.0).</param>
    /// <param name="metrics">Metrics evaluation of the current analysis, if frames were captured.</param>
    /// <returns>The priority.</returns>
    public static AiPriority Rank(QualityScore? technicalScore, MetricsEvaluation? metrics) =>
        Rank(technicalScore, metrics?.ToQualityScore(), metrics?.LumaMinimumLowest, metrics?.DynamicRangeMean);

    /// <summary>Computes the priority of one item from the stored signals (e.g. the catalogue read model).</summary>
    /// <param name="technicalScore">Technical score (missing = neutral 5.0).</param>
    /// <param name="metricsScore">Metrics score, if frames were captured.</param>
    /// <param name="lumaMinimumLowest">Lowest per-frame minimum luma, if frames were captured.</param>
    /// <param name="dynamicRangeMean">Mean dynamic range, if frames were captured.</param>
    /// <returns>The priority.</returns>
    public static AiPriority Rank(QualityScore? technicalScore, QualityScore? metricsScore, double? lumaMinimumLowest, double? dynamicRangeMean)
    {
        var technical = technicalScore?.Value ?? 5.0;
        var signals = SuspicionSignals.None;
        var points = 0.0;

        if (lumaMinimumLowest >= LiftedBlacksEverywhereThreshold)
        {
            signals |= SuspicionSignals.LiftedBlacksEverywhere;
            points += 4;
        }

        if (dynamicRangeMean < MetricsScoringPolicy.FlatRangeThreshold)
        {
            signals |= SuspicionSignals.FlatDynamicRange;
            points += 2;
        }

        if (metricsScore is { } metrics && metrics.Value <= LowMetricsThreshold)
        {
            signals |= SuspicionSignals.LowMetricsScore;
            points += 1 + ((LowMetricsThreshold - metrics.Value) / 2);
        }

        if (technical <= LowTechnicalThreshold)
        {
            signals |= SuspicionSignals.LowTechnicalScore;
            points += 1;
        }

        return new AiPriority(points, signals, technical);
    }

    /// <summary>Orders items: most suspicious first, then the lowest technical score.</summary>
    /// <typeparam name="T">Item type.</typeparam>
    /// <param name="items">The items.</param>
    /// <param name="priority">Priority selector.</param>
    /// <returns>The ordered items.</returns>
    public static IEnumerable<T> Order<T>(IEnumerable<T> items, Func<T, AiPriority> priority)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(priority);
        return items
            .Select(item => (Item: item, Priority: priority(item)))
            .OrderByDescending(x => x.Priority.Suspicion)
            .ThenBy(x => x.Priority.TechnicalScore)
            .Select(x => x.Item);
    }
}
