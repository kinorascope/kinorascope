using Kinorascope.Domain.Common;

namespace Kinorascope.Domain.Analysis;

/// <summary>
/// Score thresholds of the quality tiers, in tenths. A score belongs to the highest tier whose lower
/// bound it reaches.
/// </summary>
public sealed record TierBands
{
    private TierBands(int badFrom, int poorFrom, int standardFrom, int goodFrom, int excellentFrom)
    {
        BadFrom = badFrom;
        PoorFrom = poorFrom;
        StandardFrom = standardFrom;
        GoodFrom = goodFrom;
        ExcellentFrom = excellentFrom;
    }

    /// <summary>Gets the default bands: 2.0 / 4.0 / 5.5 / 7.0 / 8.5.</summary>
    public static TierBands Default { get; } = new(20, 40, 55, 70, 85);

    /// <summary>Gets the lower bound of <see cref="QualityTier.Bad"/> in tenths.</summary>
    public int BadFrom { get; }

    /// <summary>Gets the lower bound of <see cref="QualityTier.Poor"/> in tenths.</summary>
    public int PoorFrom { get; }

    /// <summary>Gets the lower bound of <see cref="QualityTier.Standard"/> in tenths.</summary>
    public int StandardFrom { get; }

    /// <summary>Gets the lower bound of <see cref="QualityTier.Good"/> in tenths.</summary>
    public int GoodFrom { get; }

    /// <summary>Gets the lower bound of <see cref="QualityTier.Excellent"/> in tenths.</summary>
    public int ExcellentFrom { get; }

    /// <summary>Creates validated bands (strictly increasing, within 1–100).</summary>
    /// <param name="badFrom">Lower bound of Bad.</param>
    /// <param name="poorFrom">Lower bound of Poor.</param>
    /// <param name="standardFrom">Lower bound of Standard.</param>
    /// <param name="goodFrom">Lower bound of Good.</param>
    /// <param name="excellentFrom">Lower bound of Excellent.</param>
    /// <returns>The bands.</returns>
    public static TierBands Create(int badFrom, int poorFrom, int standardFrom, int goodFrom, int excellentFrom)
    {
        var bounds = new[] { badFrom, poorFrom, standardFrom, goodFrom, excellentFrom };
        if (bounds.Any(b => b is < 1 or > QualityScore.MaximumTenths) ||
            bounds.Zip(bounds.Skip(1)).Any(pair => pair.First >= pair.Second))
        {
            throw new DomainException("Tier bounds must be strictly increasing between 0.1 and 10.0.");
        }

        return new TierBands(badFrom, poorFrom, standardFrom, goodFrom, excellentFrom);
    }

    /// <summary>Classifies a score.</summary>
    /// <param name="score">The score.</param>
    /// <returns>The tier.</returns>
    public QualityTier Classify(QualityScore score) => score.Tenths switch
    {
        var t when t >= ExcellentFrom => QualityTier.Excellent,
        var t when t >= GoodFrom => QualityTier.Good,
        var t when t >= StandardFrom => QualityTier.Standard,
        var t when t >= PoorFrom => QualityTier.Poor,
        var t when t >= BadFrom => QualityTier.Bad,
        _ => QualityTier.Unwatchable,
    };
}
