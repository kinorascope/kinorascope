using Kinorascope.Domain.Common;
using Kinorascope.Domain.Usage;
using Shouldly;
using Xunit;

namespace Kinorascope.Domain.Tests.Usage;

public sealed class QuotaTests
{
    private static readonly DateTime Now = TestData.Now;
    private static readonly DateTime FiveHourReset = Now.AddHours(2);
    private static readonly DateTime WeeklyReset = Now.AddDays(3);

    private static QuotaSnapshot Snapshot(double fiveHour, double weekly, bool limitReached = false, DateTime? fiveHourReset = null) =>
        QuotaSnapshot.Capture(Now, new QuotaWindow(fiveHour, fiveHourReset ?? FiveHourReset), new QuotaWindow(weekly, WeeklyReset),
            "allowed", "five_hour", QuotaSnapshotSource.RateLimitEvent, limitReached);

    [Fact]
    public void Allows_below_ceilings()
    {
        var decision = QuotaGuardPolicy.Default.Decide(Snapshot(0.23, 0.36), Now);

        decision.IsAllowed.ShouldBeTrue();
        decision.IsQuotaKnown.ShouldBeTrue();
    }

    [Fact]
    public void Allows_but_marks_unknown_without_snapshot() =>
        QuotaGuardPolicy.Default.Decide(null, Now).IsQuotaKnown.ShouldBeFalse();

    [Fact]
    public void Pauses_at_the_five_hour_ceiling_until_reset_plus_delay()
    {
        var decision = QuotaGuardPolicy.Default.Decide(Snapshot(0.70, 0.36), Now);

        decision.IsAllowed.ShouldBeFalse();
        decision.ResumeAtUtc.ShouldBe(FiveHourReset.AddMinutes(2));
        decision.Reason.ShouldContain("5-hour");
    }

    [Fact]
    public void Pauses_at_the_weekly_ceiling_until_its_reset_plus_delay()
    {
        var decision = QuotaGuardPolicy.Default.Decide(Snapshot(0.10, 0.80), Now);

        decision.IsAllowed.ShouldBeFalse();
        decision.ResumeAtUtc.ShouldBe(WeeklyReset.AddMinutes(2));
        decision.Reason.ShouldContain("Weekly");
    }

    [Fact]
    public void Only_the_two_ceilings_pause_however_much_the_week_has_grown()
    {
        // 2026-11-23: the week grew from 3 % to 52 % (mostly the user's own use) while the analyzer made 18 calls — the old weekly
        // allowance of 25 pp paused the analysis; below both ceilings it now goes on.
        QuotaGuardPolicy.Default.Decide(Snapshot(0.20, 0.52), Now).IsAllowed.ShouldBeTrue();
        QuotaGuardPolicy.Default.Decide(Snapshot(0.69, 0.79), Now).IsAllowed.ShouldBeTrue();

        var custom = QuotaGuardPolicy.Create(0.50, 0.60, TimeSpan.FromMinutes(2));
        custom.Decide(Snapshot(0.50, 0.10), Now).Reason.ShouldContain("5-hour");
        custom.Decide(Snapshot(0.10, 0.60), Now).Reason.ShouldContain("Weekly");
        custom.Decide(Snapshot(0.49, 0.59), Now).IsAllowed.ShouldBeTrue();
    }

    [Fact]
    public void Stale_window_after_reset_does_not_block()
    {
        var decision = QuotaGuardPolicy.Default.Decide(Snapshot(0.95, 0.36, fiveHourReset: Now.AddMinutes(-1)), Now);

        decision.IsAllowed.ShouldBeTrue();
    }

    [Fact]
    public void Reported_limit_pauses_until_the_earliest_future_reset()
    {
        var decision = QuotaGuardPolicy.Default.Decide(Snapshot(0.30, 0.40, limitReached: true), Now);

        decision.IsAllowed.ShouldBeFalse();
        decision.ResumeAtUtc.ShouldBe(FiveHourReset.AddMinutes(2));
    }

    [Fact]
    public void Policy_validation()
    {
        Should.Throw<DomainException>(() => QuotaGuardPolicy.Create(1.5, 0.8, TimeSpan.Zero));
        Should.Throw<DomainException>(() => QuotaGuardPolicy.Create(0.7, 0.01, TimeSpan.Zero));
        QuotaGuardPolicy.Create(0.6, 0.7, TimeSpan.FromMinutes(1)).FiveHourCeiling.ShouldBe(0.6);
    }

    [Fact]
    public void Capacity_is_learned_from_consecutive_calls_in_one_window()
    {
        var calls = Enumerable.Range(0, 11)
            .Select(i => Call(Now.AddMinutes(i), 0.20 + (i * 0.005), FiveHourReset))
            .ToList();

        var estimate = CapacityEstimator.Estimate(calls, Snapshot(0.25, 0.36), QuotaGuardPolicy.Default);

        estimate.FiveHourCostPerItem!.Value.ShouldBe(0.006, 0.0001); // (0.05 measured + 0.01 reporting step) / 10
        estimate.ItemsUntilFiveHourCeiling!.Value.ShouldBeInRange(74, 75); // 0.45 headroom / 0.006 per item
        estimate.SampleSize.ShouldBe(11);
    }

    [Fact]
    public void A_window_that_did_not_move_still_gives_a_finite_upper_bound()
    {
        // Observed: 21 sonnet assessments, weekly utilisation stayed at 39 %.
        var calls = Enumerable.Range(0, 21).Select(i => Call(Now.AddMinutes(i), 0.39, FiveHourReset)).ToList();

        var estimate = CapacityEstimator.Estimate(calls, Snapshot(0.39, 0.36), QuotaGuardPolicy.Default);

        estimate.FiveHourCostPerItem!.Value.ShouldBe(0.0005, 0.00001);
        estimate.ItemsUntilFiveHourCeiling!.Value.ShouldBeInRange(619, 620); // 0.31 headroom / 0.0005
    }

    [Fact]
    public void A_window_reset_between_two_calls_is_not_counted_as_growth()
    {
        var calls = Enumerable.Range(0, 6).Select(i => Call(Now.AddMinutes(i), 0.5 + (i * 0.01), Now.AddMinutes(-30)))
            .Concat(Enumerable.Range(0, 3).Select(i => Call(Now.AddMinutes(6 + i), 0.01 * i, FiveHourReset)))
            .ToList();

        // 5 pairs (+0.05) in the old window, 2 pairs (+0.02) in the new one; the reset pair is skipped.
        CapacityEstimator.Estimate(calls, Snapshot(0.02, 0.36), QuotaGuardPolicy.Default).FiveHourCostPerItem!.Value.ShouldBe(0.08 / 7, 0.00001);
    }

    [Fact]
    public void Usage_between_bursts_is_not_charged_to_the_analyzer()
    {
        // Two analyzer sessions two hours apart; the user used 30 % of the window in between.
        var calls = Enumerable.Range(0, 6).Select(i => Call(Now.AddMinutes(i), 0.10 + (i * 0.001), FiveHourReset))
            .Concat(Enumerable.Range(0, 6).Select(i => Call(Now.AddHours(2).AddMinutes(i), 0.40 + (i * 0.001), FiveHourReset)))
            .ToList();

        var estimate = CapacityEstimator.Estimate(calls, Snapshot(0.41, 0.36), QuotaGuardPolicy.Default);

        estimate.FiveHourCostPerItem!.Value.ShouldBe((0.010 + 0.01) / 10, 0.00001);
        estimate.SampleSize.ShouldBe(12);
    }

    [Fact]
    public void Isolated_calls_give_no_estimate()
    {
        var calls = Enumerable.Range(0, 8).Select(i => Call(Now.AddMinutes(i * 30), 0.10 + (i * 0.05), FiveHourReset)).ToList();

        CapacityEstimator.Estimate(calls, Snapshot(0.5, 0.36), QuotaGuardPolicy.Default).FiveHourCostPerItem.ShouldBeNull();
    }

    [Fact]
    public void Token_usage_context_tokens()
    {
        var tokens = new TokenUsage(2, 0, 2418, 210, 119);

        tokens.ContextTokens.ShouldBe(2420);
        var record = AiUsageRecord.Create(Now, AiCallPurpose.Assessment, "claude-sonnet-5-5", "v1", MediaItemId.New(), tokens,
            200_000, 0.0128, 2245, 2, true, null, null, null);
        record.ContextUsedFraction!.Value.ShouldBe(0.0121, 0.0001);
    }

    private static AiUsageRecord Call(DateTime at, double fiveHour, DateTime reset) =>
        AiUsageRecord.Create(at, AiCallPurpose.Assessment, "claude-sonnet-5-5", "v1", MediaItemId.New(), TokenUsage.None,
            200_000, 0.01, 2000, 2, true, null, new QuotaWindow(fiveHour, reset), new QuotaWindow(0.36, WeeklyReset));
}
