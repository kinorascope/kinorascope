using Kinorascope.Domain.Common;

namespace Kinorascope.Domain.Analysis;

/// <summary>
/// Weights of the final-score blend. The assessed weights apply when an AI verdict exists;
/// the provisional weights apply without one.
/// </summary>
public sealed record ScoringWeights
{
    private const double Tolerance = 0.001;

    private ScoringWeights(double ai, double technical, double metrics, double provisionalTechnical, double provisionalMetrics)
    {
        Ai = ai;
        Technical = technical;
        Metrics = metrics;
        ProvisionalTechnical = provisionalTechnical;
        ProvisionalMetrics = provisionalMetrics;
    }

    /// <summary>Gets the weight of the AI score when an AI verdict exists.</summary>
    public double Ai { get; }

    /// <summary>Gets the weight of the technical score when an AI verdict exists.</summary>
    public double Technical { get; }

    /// <summary>Gets the weight of the metrics score when an AI verdict exists.</summary>
    public double Metrics { get; }

    /// <summary>Gets the weight of the technical score without an AI verdict.</summary>
    public double ProvisionalTechnical { get; }

    /// <summary>Gets the weight of the metrics score without an AI verdict.</summary>
    public double ProvisionalMetrics { get; }

    /// <summary>
    /// Gets the default weights for SD-oriented libraries: AI 0.70, technical 0.20, metrics 0.10; provisional technical 0.85,
    /// metrics 0.15 (the local metrics did not agree with the AI on a random sample, so they weigh less before the AI has seen an
    /// item).
    /// </summary>
    public static ScoringWeights StandardDefinition { get; } = new(0.70, 0.20, 0.10, 0.85, 0.15);

    /// <summary>Gets the default weights for HD-oriented libraries: AI 0.50, technical 0.40, metrics 0.10.</summary>
    public static ScoringWeights HighDefinition { get; } = new(0.50, 0.40, 0.10, 0.85, 0.15);

    /// <summary>Returns the default weights of a scoring profile.</summary>
    /// <param name="profile">The profile.</param>
    /// <returns>The weights.</returns>
    public static ScoringWeights ForProfile(ScoringProfile profile) =>
        profile == ScoringProfile.HighDefinition ? HighDefinition : StandardDefinition;

    /// <summary>Creates validated weights; each group must sum to 1.</summary>
    /// <param name="ai">AI weight (assessed).</param>
    /// <param name="technical">Technical weight (assessed).</param>
    /// <param name="metrics">Metrics weight (assessed).</param>
    /// <param name="provisionalTechnical">Technical weight (provisional).</param>
    /// <param name="provisionalMetrics">Metrics weight (provisional).</param>
    /// <returns>The weights.</returns>
    public static ScoringWeights Create(
        double ai, double technical, double metrics, double provisionalTechnical, double provisionalMetrics)
    {
        foreach (var (value, name) in new[]
                 {
                     (ai, nameof(ai)), (technical, nameof(technical)), (metrics, nameof(metrics)),
                     (provisionalTechnical, nameof(provisionalTechnical)), (provisionalMetrics, nameof(provisionalMetrics)),
                 })
        {
            Guard.InRange(value, 0.0, 1.0, name);
        }

        if (Math.Abs(ai + technical + metrics - 1.0) > Tolerance)
        {
            throw new DomainException("AI, technical and metrics weights must sum to 1.");
        }

        if (Math.Abs(provisionalTechnical + provisionalMetrics - 1.0) > Tolerance)
        {
            throw new DomainException("Provisional technical and metrics weights must sum to 1.");
        }

        return new ScoringWeights(ai, technical, metrics, provisionalTechnical, provisionalMetrics);
    }
}
