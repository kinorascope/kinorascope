using Kinorascope.Application.Analysis;
using Kinorascope.Application.Settings;
using Kinorascope.Application.Usage;
using Kinorascope.Domain.Analysis;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Common;
using Kinorascope.Domain.Usage;
using Shouldly;
using Xunit;

namespace Kinorascope.Application.Tests;

/// <summary>The Anthropic API's spending limits (never above a limit, in dollars or tokens): pure rules.</summary>
public sealed class ApiSpendingTests
{
    private static readonly TimeZoneInfo PlusOne = TimeZoneInfo.CreateCustomTimeZone("Test+1", TimeSpan.FromHours(1), "Test+1", "Test+1");
    private static readonly DateTime Noon = new(2026, 11, 15, 11, 0, 0, DateTimeKind.Utc); // 12:00 local

    [Fact]
    public void A_calls_cost_follows_its_tokens_and_the_models_prices()
    {
        var tokens = new TokenUsage(InputTokens: 1_000, CacheReadTokens: 2_000, CacheWriteTokens: 3_000, OutputTokens: 250, ThinkingTokens: 0);
        ApiModels.PriceOf("claude-sonnet-5-5").Cost(tokens).ShouldBe(((1_000 * 2.00) + (2_000 * 0.10) + (3_000 * 2.50) + (250 * 10.00)) / 1_000_000, 1e-12);
        ApiModels.PriceOf("claude-opus-5-5").Cost(tokens).ShouldBe(((1_000 * 4.00) + (2_000 * 0.20) + (3_000 * 5.00) + (250 * 20.00)) / 1_000_000, 1e-12);
    }

    [Fact]
    public void The_worst_case_of_a_call_takes_every_image_at_its_largest_and_the_whole_output_cap()
    {
        var (tokens, cost) = ApiModels.WorstCase(Request("sonnet", images: 2));

        var input = ApiModels.FixedInputTokens + (2 * ApiModels.MaxImageTokens);
        tokens.ShouldBe(input + ApiModels.MaxOutputTokens);
        cost.ShouldBe(((input * 2.00) + (ApiModels.MaxOutputTokens * 10.00)) / 1_000_000, 1e-12);
    }

    [Fact]
    public void A_call_that_still_fits_both_limits_is_allowed()
    {
        var limits = new AnthropicApiSettings { DailyLimitUsd = 5, MonthlyLimitUsd = 20 };
        ApiSpendingPolicy.Decide(Used(4.90), Used(19.90), (10_000, 0.05), limits, Noon, PlusOne).IsAllowed.ShouldBeTrue();
    }

    [Fact]
    public void A_call_that_would_take_the_day_over_waits_for_the_next_local_midnight()
    {
        var limits = new AnthropicApiSettings { DailyLimitUsd = 5, MonthlyLimitUsd = 20 };

        var decision = ApiSpendingPolicy.Decide(Used(4.96), Used(10), (10_000, 0.05), limits, Noon, PlusOne);

        decision.IsAllowed.ShouldBeFalse("4.96 + 0.05 would be over 5 — the limit is never crossed");
        decision.ResumeAtUtc.ShouldBe(new DateTime(2026, 11, 15, 23, 0, 0, DateTimeKind.Utc), "midnight of the 16th, local time");
        decision.Reason!.ShouldContain("daily");
    }

    [Fact]
    public void A_call_that_would_take_the_month_over_waits_for_the_next_month()
    {
        var limits = new AnthropicApiSettings { DailyLimitUsd = 5, MonthlyLimitUsd = 20 };

        var decision = ApiSpendingPolicy.Decide(Used(0.10), Used(19.99), (10_000, 0.05), limits, Noon, PlusOne);

        decision.IsAllowed.ShouldBeFalse();
        decision.ResumeAtUtc.ShouldBe(new DateTime(2026, 11, 30, 23, 0, 0, DateTimeKind.Utc), "1 December, local midnight");
        decision.Reason!.ShouldContain("monthly");
    }

    [Fact]
    public void Limits_in_tokens_count_tokens_and_a_limit_of_nothing_lets_nothing_through()
    {
        var tokens = new AnthropicApiSettings { Unit = SpendingUnit.Tokens, DailyLimitTokens = 100_000, MonthlyLimitTokens = 1_000_000 };
        ApiSpendingPolicy.Decide(new UsageTotals(1000, 80_000, 9), new UsageTotals(1000, 80_000, 9), (15_000, 9.99), tokens, Noon, PlusOne)
            .IsAllowed.ShouldBeTrue("the dollars do not count in tokens");
        ApiSpendingPolicy.Decide(new UsageTotals(0, 90_000, 9), new UsageTotals(0, 90_000, 9), (15_000, 0.01), tokens, Noon, PlusOne)
            .IsAllowed.ShouldBeFalse();

        var nothing = new AnthropicApiSettings { DailyLimitUsd = 0, MonthlyLimitUsd = 20 };
        ApiSpendingPolicy.Decide(UsageTotals.None, UsageTotals.None, (1, 0.000_001), nothing, Noon, PlusOne).IsAllowed.ShouldBeFalse();
    }

    [Fact]
    public void A_day_and_a_month_follow_the_users_calendar()
    {
        var lateEvening = new DateTime(2026, 11, 30, 23, 30, 0, DateTimeKind.Utc); // 00:30 on 1 December, local

        var (day, month) = ApiSpendingPolicy.PeriodStarts(lateEvening, PlusOne);

        day.ShouldBe(new DateTime(2026, 11, 30, 23, 0, 0, DateTimeKind.Utc));
        month.ShouldBe(new DateTime(2026, 11, 30, 23, 0, 0, DateTimeKind.Utc));
        ApiSpendingPolicy.PeriodStarts(Noon, PlusOne).MonthUtc.ShouldBe(new DateTime(2026, 10, 31, 23, 0, 0, DateTimeKind.Utc));
    }

    private static UsageTotals Used(double dollars) => new(dollars, 0, 1);

    internal static VisionAssessmentRequest Request(string model, int images) => new(
        MediaItemId.New(),
        model,
        "low",
        [.. Enumerable.Range(1, images).Select(index => new VisionImage($@"C:\frames\{index}.jpg", FrameKind.Sampled, index, TimeSpan.FromMinutes(index)))],
        new VisionMetadata(null, null, LibraryKind.Movies, "avi", "mpeg4", 720, 288, 25, 900, 0.17, 100, HdrFormat.Sdr, false, 1),
        AiCallPurpose.Assessment);
}
