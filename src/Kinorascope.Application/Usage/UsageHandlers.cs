using Microsoft.Extensions.Logging;
using Kinorascope.Application.Abstractions;
using Kinorascope.Application.Analysis;
using Kinorascope.Application.Settings;
using Kinorascope.Domain.Common;
using Kinorascope.Domain.Usage;

namespace Kinorascope.Application.Usage;

/// <summary>What the quota widget and the Claude usage page show.</summary>
/// <param name="Latest">Latest snapshot.</param>
/// <param name="Policy">Configured ceilings.</param>
/// <param name="Decision">Current Quota Guard decision.</param>
/// <param name="Capacity">Capacity estimate.</param>
public sealed record QuotaStatus(QuotaSnapshot? Latest, QuotaGuardPolicy Policy, QuotaDecision Decision, CapacityEstimate Capacity)
{
    /// <summary>Gets the weekly utilisation left below the weekly ceiling (fraction; the whole ceiling when the week is unknown or reset).</summary>
    /// <param name="nowUtc">Current time (UTC).</param>
    /// <returns>The headroom, never negative.</returns>
    public double WeeklyHeadroom(DateTime nowUtc) =>
        Math.Max(0, Policy.WeeklyCeiling - (Latest?.SevenDay is { } week && !week.HasResetBy(nowUtc) ? week.Utilization : 0));
}

/// <summary>Evaluates the Quota Guard. Shared by the status query and the assessment handlers.</summary>
public sealed class QuotaGuardService(QuotaTracker tracker, IUsageRepository usage, ISettingsStore settings, IClock clock)
{
    /// <summary>Computes the current status.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The status.</returns>
    public async Task<QuotaStatus> GetStatusAsync(CancellationToken cancellationToken)
    {
        var now = clock.UtcNow;
        var policy = settings.Current.QuotaGuard.ToPolicy();
        var latest = tracker.Latest ?? await usage.GetLatestSnapshotAsync(cancellationToken).ConfigureAwait(false);
        if (latest is not null && tracker.Latest is null)
        {
            tracker.Record(latest);
        }

        var recent = await usage.GetRecordsSinceAsync(now.AddDays(-8), cancellationToken).ConfigureAwait(false);
        var decision = policy.Decide(latest, now);
        var capacity = CapacityEstimator.Estimate(recent.TakeLast(200), latest, policy);
        return new QuotaStatus(latest, policy, decision, capacity);
    }
}

/// <summary>Returns the quota status.</summary>
/// <param name="guard">The guard service.</param>
public sealed class GetQuotaStatusHandler(QuotaGuardService guard)
{
    /// <summary>Loads the status.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The status.</returns>
    public Task<QuotaStatus> HandleAsync(CancellationToken cancellationToken) => guard.GetStatusAsync(cancellationToken);
}

/// <summary>Refreshes the quota with a minimal ping call — none while the user turned Claude Code off (Settings → Online services).</summary>
public sealed class RefreshQuotaHandler(
    IAiQuotaProbe probe, UsageRecorder recorder, IUnitOfWork unitOfWork, ILogger<RefreshQuotaHandler> logger, OnlineServices.OnlineServiceRegistry services)
{
    /// <summary>Error code: Claude Code is turned off.</summary>
    public const string TurnedOffCode = "Quota.TurnedOff";

    /// <summary>Runs the ping.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The fresh snapshot, or why it failed.</returns>
    public async Task<Result<QuotaSnapshot>> HandleAsync(CancellationToken cancellationToken)
    {
        if (services.IsTurnedOff(ServiceId.ClaudeCode))
        {
            logger.LogDebug("Quota not refreshed: Claude Code is turned off in Settings → Online services");
            return Result.Failure<QuotaSnapshot>(new Error(TurnedOffCode, "Claude Code is turned off in Settings → Online services."));
        }

        var result = await probe.PingAsync(cancellationToken).ConfigureAwait(false);
        if (result.Report is { } report)
        {
            recorder.Record(report, AiCallPurpose.Ping, null, null, result.Failure is null, result.ErrorMessage);
            await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        if (result.Report?.Quota is { } snapshot)
        {
            logger.LogInformation("Quota refreshed: 5h {FiveHour:P0}, week {Weekly:P0}", snapshot.FiveHour?.Utilization, snapshot.SevenDay?.Utilization);
            return Result.Success(snapshot);
        }

        return Result.Failure<QuotaSnapshot>(new Error(
            "Quota.Unavailable", result.ErrorMessage ?? "The CLI did not report the quota (rate_limit_event missing)."));
    }
}

/// <summary>Usage numbers for the Claude usage page.</summary>
/// <param name="LastCall">Most recent call.</param>
/// <param name="TodayCalls">Calls today (local day boundary in UTC).</param>
/// <param name="TodayTokens">Tokens today.</param>
/// <param name="TodayListCostUsd">List-price equivalent today.</param>
/// <param name="WeekCalls">Calls in the last 7 days.</param>
/// <param name="WeekTokens">Tokens in the last 7 days.</param>
/// <param name="WeekListCostUsd">List-price equivalent in the last 7 days.</param>
/// <param name="CallsPerModel">Calls per model in the last 7 days.</param>
/// <param name="Snapshots">Quota snapshots of the last 7 days (for the chart).</param>
/// <param name="RecentCalls">The 50 most recent calls.</param>
public sealed record UsageStatistics(
    AiUsageRecord? LastCall,
    int TodayCalls,
    long TodayTokens,
    double TodayListCostUsd,
    int WeekCalls,
    long WeekTokens,
    double WeekListCostUsd,
    IReadOnlyDictionary<string, int> CallsPerModel,
    IReadOnlyList<QuotaSnapshot> Snapshots,
    IReadOnlyList<AiUsageRecord> RecentCalls);

/// <summary>Builds <see cref="UsageStatistics"/>.</summary>
public sealed class GetUsageStatisticsHandler(IUsageRepository usage, IClock clock)
{
    /// <summary>Loads the statistics.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The statistics.</returns>
    public async Task<UsageStatistics> HandleAsync(CancellationToken cancellationToken)
    {
        var now = clock.UtcNow;
        var weekStart = now.AddDays(-7);
        var todayStart = DateTime.SpecifyKind(now.ToLocalTime().Date.ToUniversalTime(), DateTimeKind.Utc);
        var week = await usage.GetRecordsSinceAsync(weekStart, cancellationToken).ConfigureAwait(false);
        var snapshots = await usage.GetSnapshotsSinceAsync(weekStart, cancellationToken).ConfigureAwait(false);
        var recent = await usage.GetRecentRecordsAsync(50, cancellationToken).ConfigureAwait(false);
        var today = week.Where(r => r.StartedAtUtc >= todayStart).ToList();

        return new UsageStatistics(
            recent.FirstOrDefault(),
            today.Count,
            today.Sum(r => r.Tokens.TotalTokens),
            today.Sum(r => r.ListCostUsd ?? 0),
            week.Count,
            week.Sum(r => r.Tokens.TotalTokens),
            week.Sum(r => r.ListCostUsd ?? 0),
            week.GroupBy(r => r.Model).ToDictionary(g => g.Key, g => g.Count()),
            snapshots,
            recent);
    }
}

/// <summary>
/// Checks the AI provider. The self-test (one small call) runs only after the user agreed to send frames to Claude; a check that finds
/// Claude Code signed out clears the stored answer, so the next sign-in asks again (<see cref="ClaudeConsentPolicy"/>).
/// </summary>
/// <param name="healthCheck">The provider health check.</param>
/// <param name="settings">Settings store (the consent).</param>
/// <param name="logger">Logger.</param>
public sealed class CheckProviderHealthHandler(IAiProviderHealthCheck healthCheck, ISettingsStore settings, ILogger<CheckProviderHealthHandler> logger)
{
    /// <summary>Runs the check.</summary>
    /// <param name="runSelfTest">Also run the compatibility self-test (skipped without the user's consent).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The health report.</returns>
    public async Task<ProviderHealth> HandleAsync(bool runSelfTest, CancellationToken cancellationToken)
    {
        var health = await healthCheck.CheckAsync(runSelfTest && ClaudeConsentPolicy.IsGiven(settings.Current.Claude), cancellationToken).ConfigureAwait(false);
        var current = settings.Current;
        if (ClaudeConsentPolicy.ClearsOnSignOut(health, current.Claude))
        {
            current.Claude.FramesConsentUtc = null;
            current.Claude.FramesConsentDeclined = false;
            await settings.SaveAsync(current, cancellationToken).ConfigureAwait(false);
            logger.LogInformation("Claude Code is signed out — the consent to send frames was cleared; the next sign-in asks again");
        }

        return health;
    }
}
