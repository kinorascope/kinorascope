namespace Kinorascope.Domain.Usage;

/// <summary>Forecast of how many more items fit below the quota ceilings.</summary>
/// <param name="FiveHourCostPerItem">Average 5-hour utilisation per item (fraction), when measurable.</param>
/// <param name="WeeklyCostPerItem">Average weekly utilisation per item (fraction), when measurable.</param>
/// <param name="ItemsUntilFiveHourCeiling">Items that fit until the 5-hour ceiling, when estimable.</param>
/// <param name="ItemsUntilWeeklyCeiling">Items that fit until the weekly ceiling, when estimable.</param>
/// <param name="SampleSize">Number of calls the estimate is based on.</param>
public sealed record CapacityEstimate(
    double? FiveHourCostPerItem,
    double? WeeklyCostPerItem,
    int? ItemsUntilFiveHourCeiling,
    int? ItemsUntilWeeklyCeiling,
    int SampleSize);

/// <summary>
/// Learns the quota cost per item from <em>bursts</em> of analyzer calls: only pairs of consecutive calls that are at
/// most <see cref="BurstGap"/> apart and in the same window (same reset time) count, so the user's own usage between
/// two analyzer sessions is not charged to the analyzer (an estimate over a whole window was 10×
/// too high while the user worked in Claude Code). Cost = (Σ growth within the pairs + one reporting step) / pairs. The
/// CLI reports utilisation in whole percent, so adding the step gives an upper bound (a window that did not move over
/// 20 calls still yields a finite, safe estimate). Usage that overlaps a burst is still included — the estimate errs on
/// the expensive (safe) side. Pure.
/// </summary>
public static class CapacityEstimator
{
    /// <summary>Minimum number of calls in one window before an estimate is made.</summary>
    public const int MinimumSample = 5;

    /// <summary>Granularity of the reported utilisation (0.01 = 1 %).</summary>
    public const double ReportingStep = 0.01;

    /// <summary>Largest gap between two calls of one burst (an AI call takes ≈ 7 s; retries back off up to 10 s).</summary>
    public static readonly TimeSpan BurstGap = TimeSpan.FromMinutes(3);

    /// <summary>Estimates capacity.</summary>
    /// <param name="recentCalls">Recent assessment calls (any order).</param>
    /// <param name="latest">The latest snapshot.</param>
    /// <param name="policy">The quota guard policy (ceilings).</param>
    /// <returns>The estimate.</returns>
    public static CapacityEstimate Estimate(IEnumerable<AiUsageRecord> recentCalls, QuotaSnapshot? latest, QuotaGuardPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(recentCalls);
        ArgumentNullException.ThrowIfNull(policy);

        var calls = recentCalls
            .Where(c => c.Purpose is AiCallPurpose.Assessment or AiCallPurpose.SecondOpinion)
            .OrderBy(c => c.StartedAtUtc)
            .ToList();

        var fiveHourCost = CostPerCall(calls, c => c.FiveHourAtStart, out var fiveHourSample);
        var weeklyCost = CostPerCall(calls, c => c.SevenDayAtStart, out var weeklySample);

        return new CapacityEstimate(
            fiveHourCost,
            weeklyCost,
            ItemsUntil(policy.FiveHourCeiling, latest?.FiveHour, fiveHourCost),
            ItemsUntil(policy.WeeklyCeiling, latest?.SevenDay, weeklyCost),
            Math.Max(fiveHourSample, weeklySample));
    }

    private static double? CostPerCall(List<AiUsageRecord> calls, Func<AiUsageRecord, QuotaWindow?> window, out int sample)
    {
        double growth = 0;
        int pairs = 0, bursts = 0;
        (DateTime At, QuotaWindow Window)? previous = null;
        var chained = false;
        foreach (var call in calls)
        {
            if (window(call) is not { } current)
            {
                previous = null;
                chained = false;
                continue;
            }

            if (previous is { } last && last.Window.ResetsAtUtc == current.ResetsAtUtc && call.StartedAtUtc - last.At <= BurstGap)
            {
                growth += Math.Max(0, current.Utilization - last.Window.Utilization);
                pairs++;
                if (!chained)
                {
                    bursts++;
                    chained = true;
                }
            }
            else
            {
                chained = false;
            }

            previous = (call.StartedAtUtc, current);
        }

        sample = pairs + bursts; // calls that took part in a burst
        if (sample < MinimumSample)
        {
            return null;
        }

        return (growth + ReportingStep) / pairs;
    }

    private static int? ItemsUntil(double ceiling, QuotaWindow? current, double? costPerItem)
    {
        if (current is null || costPerItem is null)
        {
            return null;
        }

        var headroom = ceiling - current.Utilization;
        if (headroom <= 0)
        {
            return 0;
        }

        return (int)Math.Floor(headroom / costPerItem.Value);
    }
}
