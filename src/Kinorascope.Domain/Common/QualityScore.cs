using System.Globalization;

namespace Kinorascope.Domain.Common;

/// <summary>
/// A picture-quality score on the 0.0–10.0 scale with one decimal.
/// Stored as integer tenths (0–100) so that values are exact and comparisons never suffer from rounding.
/// </summary>
public readonly record struct QualityScore : IComparable<QualityScore>
{
    /// <summary>The highest possible score expressed in tenths.</summary>
    public const int MaximumTenths = 100;

    private QualityScore(int tenths)
    {
        Tenths = tenths;
    }

    /// <summary>Gets the lowest possible score (0.0).</summary>
    public static QualityScore Minimum => new(0);

    /// <summary>Gets the highest possible score (10.0).</summary>
    public static QualityScore Maximum => new(MaximumTenths);

    /// <summary>Gets the score in tenths (0–100).</summary>
    public int Tenths { get; }

    /// <summary>Gets the score as a number between 0.0 and 10.0.</summary>
    public double Value => Tenths / 10.0;

    /// <summary>Creates a score from tenths.</summary>
    /// <param name="tenths">Value between 0 and 100.</param>
    /// <returns>The score.</returns>
    /// <exception cref="DomainException">The value is outside 0–100.</exception>
    public static QualityScore FromTenths(int tenths) =>
        new(Guard.InRange(tenths, 0, MaximumTenths, nameof(tenths)));

    /// <summary>Creates a score from a value between 0.0 and 10.0, rounded to one decimal.</summary>
    /// <param name="value">Value between 0.0 and 10.0.</param>
    /// <returns>The score.</returns>
    /// <exception cref="DomainException">The value is outside 0.0–10.0.</exception>
    public static QualityScore From(double value)
    {
        Guard.InRange(value, 0.0, 10.0, nameof(value));
        return new((int)Math.Round(value * 10.0, MidpointRounding.AwayFromZero));
    }

    /// <summary>Creates a score from any number, clamping it into 0.0–10.0 first.</summary>
    /// <param name="value">Any finite number.</param>
    /// <returns>The clamped score.</returns>
    public static QualityScore Clamp(double value)
    {
        if (double.IsNaN(value))
        {
            return Minimum;
        }

        return From(Math.Clamp(value, 0.0, 10.0));
    }

    /// <inheritdoc />
    public int CompareTo(QualityScore other) => Tenths.CompareTo(other.Tenths);

    /// <summary>Returns the score formatted with one decimal, e.g. <c>5.7</c>.</summary>
    /// <returns>The formatted score.</returns>
    public override string ToString() => Value.ToString("0.0", CultureInfo.InvariantCulture);

    /// <summary>Compares two scores.</summary>
    public static bool operator <(QualityScore left, QualityScore right) => left.CompareTo(right) < 0;

    /// <summary>Compares two scores.</summary>
    public static bool operator >(QualityScore left, QualityScore right) => left.CompareTo(right) > 0;

    /// <summary>Compares two scores.</summary>
    public static bool operator <=(QualityScore left, QualityScore right) => left.CompareTo(right) <= 0;

    /// <summary>Compares two scores.</summary>
    public static bool operator >=(QualityScore left, QualityScore right) => left.CompareTo(right) >= 0;
}
