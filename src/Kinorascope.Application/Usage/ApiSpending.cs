using Kinorascope.Application.Analysis;
using Kinorascope.Application.Settings;
using Kinorascope.Domain.Common;
using Kinorascope.Domain.Usage;

namespace Kinorascope.Application.Usage;

/// <summary>What the API's spending limits count (a limit in dollars or tokens).</summary>
public enum SpendingUnit
{
    /// <summary>US dollars, from the tokens and the price list.</summary>
    Dollars = 0,

    /// <summary>Tokens: every input, cache and output token of the calls.</summary>
    Tokens = 1,
}

/// <summary>What one provider's calls used in a period.</summary>
/// <param name="CostUsd">Their cost (USD).</param>
/// <param name="Tokens">Their tokens (input, cache and output).</param>
/// <param name="Calls">The number of calls.</param>
public sealed record UsageTotals(double CostUsd, long Tokens, int Calls)
{
    /// <summary>Gets an empty total.</summary>
    public static UsageTotals None { get; } = new(0, 0, 0);
}

/// <summary>A model's prices per million tokens (USD).</summary>
/// <param name="Input">Uncached input.</param>
/// <param name="Output">Output, thinking included.</param>
/// <param name="CacheWrite">Input written to the prompt cache (five minutes: 1.25 × input).</param>
/// <param name="CacheRead">Input read from the prompt cache.</param>
public sealed record ModelPrice(double Input, double Output, double CacheWrite, double CacheRead)
{
    /// <summary>Returns the cost of a call's tokens.</summary>
    /// <param name="tokens">The tokens.</param>
    /// <returns>The cost (USD).</returns>
    public double Cost(TokenUsage tokens)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        return ((tokens.InputTokens * Input) + (tokens.OutputTokens * Output) + (tokens.CacheWriteTokens * CacheWrite) + (tokens.CacheReadTokens * CacheRead)) / 1_000_000.0;
    }
}

/// <summary>
/// The models the API is asked for and their prices — the Anthropic price list of 2026-11 (knowledge <i>anthropic-api</i>). The settings
/// and libraries name a model by its family (<c>sonnet</c>, <c>opus</c>, <c>haiku</c> — as Claude Code does); the API takes the current
/// model of that family. A full id (<c>claude-…</c>) passes through and is priced by its family, an unknown one at the dearest price of the
/// list, so a limit is never crossed by an underestimate.
/// </summary>
public static class ApiModels
{
    /// <summary>The output cap of every assessment (the verdict is ≈ 250 tokens).</summary>
    public const int MaxOutputTokens = 2048;

    /// <summary>The most tokens one image can take (2,576 px on the long edge).</summary>
    public const int MaxImageTokens = 4784;

    /// <summary>The input tokens of an assessment's fixed part — rubric, schema and text (≈ 2,600 measured on Claude Code's calls), rounded up.</summary>
    public const int FixedInputTokens = 3000;

    /// <summary>An SD film's input tokens, measured on 4,661 real assessments (frames ≤ 1,024 px wide).</summary>
    public const int MeasuredInputTokensSd = 4_100;

    /// <summary>An HD film's input tokens, measured on 830 real assessments (5.7 images with the native crops).</summary>
    public const int MeasuredInputTokensHd = 9_000;

    /// <summary>The output tokens of a verdict, measured (≈ 250).</summary>
    public const int MeasuredOutputTokens = 260;

    /// <summary>The rubric's tokens, read from the prompt cache after the first call (≈ 750).</summary>
    public const int RubricTokens = 750;

    /// <summary>
    /// Returns what a film costs through the API, from the measured tokens — an upper estimate: the measured input includes what Claude Code
    /// adds itself; only the rubric is counted as cached.
    /// </summary>
    /// <param name="model">The setting's model (a family or an id).</param>
    /// <param name="hd">Whether the film is HD (720p and more).</param>
    /// <returns>The cost (USD).</returns>
    public static double EstimatedCost(string? model, bool hd)
    {
        var price = PriceOf(Resolve(model));
        var input = (hd ? MeasuredInputTokensHd : MeasuredInputTokensSd) - RubricTokens;
        return ((input * price.Input) + (RubricTokens * price.CacheRead) + (MeasuredOutputTokens * price.Output)) / 1_000_000.0;
    }

    private static readonly Dictionary<string, (string Id, ModelPrice Price)> Families = new(StringComparer.OrdinalIgnoreCase)
    {
        ["sonnet"] = ("claude-sonnet-5-5", new ModelPrice(2.00, 10.00, 2.50, 0.10)),
        ["opus"] = ("claude-opus-5-5", new ModelPrice(4.00, 20.00, 5.00, 0.20)),
        ["haiku"] = ("claude-haiku-5-5", new ModelPrice(0.10, 0.50, 0.125, 0.01)),
    };

    /// <summary>Gets the price assumed for a model the list does not know (the dearest Opus of 2026: $5 / $25).</summary>
    public static ModelPrice UnknownPrice { get; } = new(5.00, 25.00, 6.25, 0.50);

    /// <summary>Returns the API model for a setting's model (a family alias or a full id).</summary>
    /// <param name="model">The setting's model.</param>
    /// <returns>The model id.</returns>
    public static string Resolve(string? model)
    {
        if (string.IsNullOrWhiteSpace(model))
        {
            return Families["sonnet"].Id;
        }

        var trimmed = model.Trim();
        return Families.TryGetValue(trimmed, out var family) ? family.Id
            : trimmed.StartsWith("claude-", StringComparison.OrdinalIgnoreCase) ? trimmed.ToLowerInvariant()
            : Families["sonnet"].Id;
    }

    /// <summary>Returns a model's prices: the list's for its family, otherwise <see cref="UnknownPrice"/>.</summary>
    /// <param name="modelId">The model id.</param>
    /// <returns>The prices.</returns>
    public static ModelPrice PriceOf(string? modelId)
    {
        if (string.IsNullOrWhiteSpace(modelId))
        {
            return UnknownPrice;
        }

        foreach (var (_, (id, price)) in Families)
        {
            if (string.Equals(modelId, id, StringComparison.OrdinalIgnoreCase))
            {
                return price;
            }
        }

        return UnknownPrice;
    }

    /// <summary>
    /// Returns the most a call can use: every image at its largest, the fixed part and the whole output cap — what the limits are checked
    /// against before a call, so a call never takes them over.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <returns>The tokens and their cost at the model's price.</returns>
    public static (long Tokens, double CostUsd) WorstCase(VisionAssessmentRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var input = FixedInputTokens + ((long)request.Images.Count * MaxImageTokens);
        var price = PriceOf(Resolve(request.ModelAlias));
        return (input + MaxOutputTokens, ((input * price.Input) + (MaxOutputTokens * price.Output)) / 1_000_000.0);
    }
}

/// <summary>Whether an AI call may be made now, and if not, why and from when on.</summary>
/// <param name="IsAllowed">Whether it may.</param>
/// <param name="Reason">Why not.</param>
/// <param name="ResumeAtUtc">When it may again (UTC), when known.</param>
public sealed record AiCallPermission(bool IsAllowed, string? Reason, DateTime? ResumeAtUtc)
{
    /// <summary>Gets the permission of a call that may be made.</summary>
    public static AiCallPermission Allowed { get; } = new(true, null, null);
}

/// <summary>One AI provider's guard before a call: Claude Code — the plan's ceilings; the API — its spending limits.</summary>
public interface IAiCallGuard
{
    /// <summary>Gets the provider the guard is for.</summary>
    ServiceId Service { get; }

    /// <summary>Checks a call.</summary>
    /// <param name="request">The call.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Whether it may be made.</returns>
    Task<AiCallPermission> CheckAsync(VisionAssessmentRequest request, CancellationToken cancellationToken);
}

/// <summary>
/// The API's spending limits (pure): today's and this month's use (the user's local calendar) plus the call's worst case must stay within
/// both limits, in the unit the user chose. A limit of 0 lets nothing through.
/// </summary>
public static class ApiSpendingPolicy
{
    /// <summary>Decides.</summary>
    /// <param name="today">The API's use since the local midnight.</param>
    /// <param name="month">The API's use since the first of the local month.</param>
    /// <param name="worst">The call's worst case (tokens, cost).</param>
    /// <param name="limits">The limits.</param>
    /// <param name="nowUtc">Now (UTC).</param>
    /// <param name="zone">The user's time zone.</param>
    /// <returns>The permission; when refused, it frees up at the next local midnight or the next month.</returns>
    public static AiCallPermission Decide(UsageTotals today, UsageTotals month, (long Tokens, double CostUsd) worst, AnthropicApiSettings limits, DateTime nowUtc, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(today);
        ArgumentNullException.ThrowIfNull(month);
        ArgumentNullException.ThrowIfNull(limits);
        ArgumentNullException.ThrowIfNull(zone);
        var dollars = limits.Unit == SpendingUnit.Dollars;
        double Used(UsageTotals totals) => dollars ? totals.CostUsd : totals.Tokens;
        var call = dollars ? worst.CostUsd : worst.Tokens;
        var local = TimeZoneInfo.ConvertTimeFromUtc(nowUtc, zone);
        if (Used(month) + call > (dollars ? limits.MonthlyLimitUsd : limits.MonthlyLimitTokens))
        {
            var next = new DateTime(local.Year, local.Month, 1, 0, 0, 0, DateTimeKind.Unspecified).AddMonths(1);
            return new AiCallPermission(false, "The Anthropic API's monthly limit is reached.", TimeZoneInfo.ConvertTimeToUtc(next, zone));
        }

        if (Used(today) + call > (dollars ? limits.DailyLimitUsd : limits.DailyLimitTokens))
        {
            return new AiCallPermission(false, "The Anthropic API's daily limit is reached.", TimeZoneInfo.ConvertTimeToUtc(local.Date.AddDays(1), zone));
        }

        return AiCallPermission.Allowed;
    }

    /// <summary>Returns the start of the user's local day and month (UTC) — the periods the limits count.</summary>
    /// <param name="nowUtc">Now (UTC).</param>
    /// <param name="zone">The user's time zone.</param>
    /// <returns>The starts.</returns>
    public static (DateTime DayUtc, DateTime MonthUtc) PeriodStarts(DateTime nowUtc, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        var local = TimeZoneInfo.ConvertTimeFromUtc(nowUtc, zone);
        return (TimeZoneInfo.ConvertTimeToUtc(local.Date, zone),
            TimeZoneInfo.ConvertTimeToUtc(new DateTime(local.Year, local.Month, 1, 0, 0, 0, DateTimeKind.Unspecified), zone));
    }
}

/// <summary>The API's guard: its spending limits (<see cref="ApiSpendingPolicy"/>) over its usage records.</summary>
/// <param name="usage">The usage records.</param>
/// <param name="settings">The settings (the limits).</param>
/// <param name="clock">Clock.</param>
public sealed class ApiSpendingGuard(IUsageRepository usage, ISettingsStore settings, Abstractions.IClock clock) : IAiCallGuard
{
    /// <summary>Gets or sets the user's time zone (tests set another one).</summary>
    public TimeZoneInfo Zone { get; set; } = TimeZoneInfo.Local;

    /// <inheritdoc />
    public ServiceId Service => ServiceId.AnthropicApi;

    /// <inheritdoc />
    public async Task<AiCallPermission> CheckAsync(VisionAssessmentRequest request, CancellationToken cancellationToken)
    {
        var now = clock.UtcNow;
        var (day, month) = ApiSpendingPolicy.PeriodStarts(now, Zone);
        var today = await usage.GetTotalsAsync(ServiceId.AnthropicApi, day, cancellationToken).ConfigureAwait(false);
        var thisMonth = await usage.GetTotalsAsync(ServiceId.AnthropicApi, month, cancellationToken).ConfigureAwait(false);
        return ApiSpendingPolicy.Decide(today, thisMonth, ApiModels.WorstCase(request), settings.Current.AnthropicApi, now, Zone);
    }
}

/// <summary>Claude Code's guard: the plan's five-hour and weekly ceilings (<see cref="QuotaGuardService"/>).</summary>
/// <param name="quota">The quota guard.</param>
public sealed class ClaudeCodeQuotaGuard(QuotaGuardService quota) : IAiCallGuard
{
    /// <inheritdoc />
    public ServiceId Service => ServiceId.ClaudeCode;

    /// <inheritdoc />
    public async Task<AiCallPermission> CheckAsync(VisionAssessmentRequest request, CancellationToken cancellationToken)
    {
        var status = await quota.GetStatusAsync(cancellationToken).ConfigureAwait(false);
        return status.Decision.IsAllowed ? AiCallPermission.Allowed : new AiCallPermission(false, status.Decision.Reason, status.Decision.ResumeAtUtc);
    }
}

/// <summary>The API's spending now: today's and this month's use against the limits (Settings, the Claude usage page).</summary>
/// <param name="Today">Since the local midnight.</param>
/// <param name="Month">Since the first of the local month.</param>
/// <param name="Limits">The limits.</param>
public sealed record ApiSpendingStatus(UsageTotals Today, UsageTotals Month, AnthropicApiSettings Limits);

/// <summary>Reads the API's spending of today and this month.</summary>
/// <param name="usage">The usage records.</param>
/// <param name="settings">The settings (the limits).</param>
/// <param name="clock">Clock.</param>
public sealed class GetApiSpendingHandler(IUsageRepository usage, ISettingsStore settings, Abstractions.IClock clock)
{
    /// <summary>Reads.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The spending.</returns>
    public async Task<ApiSpendingStatus> HandleAsync(CancellationToken cancellationToken)
    {
        var (day, month) = ApiSpendingPolicy.PeriodStarts(clock.UtcNow, TimeZoneInfo.Local);
        var today = await usage.GetTotalsAsync(ServiceId.AnthropicApi, day, cancellationToken).ConfigureAwait(false);
        var thisMonth = await usage.GetTotalsAsync(ServiceId.AnthropicApi, month, cancellationToken).ConfigureAwait(false);
        return new ApiSpendingStatus(today, thisMonth, settings.Current.AnthropicApi);
    }
}

/// <summary>Tests an Anthropic API key (Settings' <i>Test key</i>) — a free call; without the API built in it says so.</summary>
/// <param name="testers">The key test of the API adapter, when it is built in.</param>
/// <param name="logger">Logger.</param>
public sealed class TestAnthropicKeyHandler(IEnumerable<IApiKeyTester> testers, Microsoft.Extensions.Logging.ILogger<TestAnthropicKeyHandler> logger)
{
    /// <summary>Tests.</summary>
    /// <param name="candidateKey">The typed key, or <see langword="null"/> for the stored one.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The result.</returns>
    public async Task<ApiKeyTestResult> HandleAsync(string? candidateKey, CancellationToken cancellationToken)
    {
        if (testers.FirstOrDefault() is not { } tester)
        {
            return new ApiKeyTestResult(false, "The Anthropic API is not part of this build.");
        }

        var result = await tester.TestAsync(candidateKey, cancellationToken).ConfigureAwait(false);
        Microsoft.Extensions.Logging.LoggerExtensions.LogInformation(logger, "Anthropic API key test: {Result}", result.IsValid ? "accepted" : "refused");
        return result;
    }
}
