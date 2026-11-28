using Kinorascope.Domain.Common;

namespace Kinorascope.Domain.Usage;

/// <summary>Whether AI work may proceed.</summary>
public enum QuotaDecisionKind
{
    /// <summary>The call may be made.</summary>
    Allow = 0,

    /// <summary>AI work must pause until <see cref="QuotaDecision.ResumeAtUtc"/>.</summary>
    Pause = 1,
}

/// <summary>Decision of the Quota Guard.</summary>
/// <param name="Kind">Allow or pause.</param>
/// <param name="ResumeAtUtc">When work may resume (pauses only).</param>
/// <param name="Reason">English explanation for logs and the UI.</param>
/// <param name="IsQuotaKnown"><see langword="false"/> when no usable snapshot existed.</param>
public sealed record QuotaDecision(QuotaDecisionKind Kind, DateTime? ResumeAtUtc, string Reason, bool IsQuotaKnown)
{
    /// <summary>Gets a value indicating whether the call may be made.</summary>
    public bool IsAllowed => Kind == QuotaDecisionKind.Allow;
}

/// <summary>
/// The Quota Guard: keeps headroom for the user's own Claude usage by pausing AI work when the 5-hour or the weekly
/// utilisation reaches its ceiling, and resumes after the window resets (or as soon as the ceilings allow again). Only these
/// two ceilings pause the work — the weekly analyzer allowance is gone (2026-11-23): measured as the
/// week's growth since the analyzer's first call it charged the user's own use to the analyzer (49 pp for 18 calls). Pure.
/// </summary>
public sealed record QuotaGuardPolicy
{
    private QuotaGuardPolicy(double fiveHourCeiling, double weeklyCeiling, TimeSpan resumeDelay)
    {
        FiveHourCeiling = fiveHourCeiling;
        WeeklyCeiling = weeklyCeiling;
        ResumeDelay = resumeDelay;
    }

    /// <summary>Gets the defaults confirmed by the user: 70 % / 80 %, resume 2 minutes after reset.</summary>
    public static QuotaGuardPolicy Default { get; } = new(0.70, 0.80, TimeSpan.FromMinutes(2));

    /// <summary>Gets the 5-hour ceiling (fraction 0–1).</summary>
    public double FiveHourCeiling { get; }

    /// <summary>Gets the weekly ceiling (fraction 0–1).</summary>
    public double WeeklyCeiling { get; }

    /// <summary>Gets the delay after a reset before work resumes.</summary>
    public TimeSpan ResumeDelay { get; }

    /// <summary>Creates a validated policy.</summary>
    /// <param name="fiveHourCeiling">5-hour ceiling (0.05–1).</param>
    /// <param name="weeklyCeiling">Weekly ceiling (0.05–1).</param>
    /// <param name="resumeDelay">Delay after a reset.</param>
    /// <returns>The policy.</returns>
    public static QuotaGuardPolicy Create(double fiveHourCeiling, double weeklyCeiling, TimeSpan resumeDelay)
    {
        Guard.InRange(fiveHourCeiling, 0.05, 1.0, nameof(fiveHourCeiling));
        Guard.InRange(weeklyCeiling, 0.05, 1.0, nameof(weeklyCeiling));
        if (resumeDelay < TimeSpan.Zero)
        {
            throw new DomainException("Resume delay must not be negative.");
        }

        return new QuotaGuardPolicy(fiveHourCeiling, weeklyCeiling, resumeDelay);
    }

    /// <summary>Decides whether the next AI call may be made.</summary>
    /// <param name="latest">The latest quota snapshot, if any.</param>
    /// <param name="nowUtc">Current time (UTC).</param>
    /// <returns>The decision.</returns>
    public QuotaDecision Decide(QuotaSnapshot? latest, DateTime nowUtc)
    {
        Guard.Utc(nowUtc, nameof(nowUtc));
        if (latest is null)
        {
            return new QuotaDecision(QuotaDecisionKind.Allow, null, "No quota snapshot yet; the next call reports it.", false);
        }

        var fiveHour = latest.FiveHour is { } f && !f.HasResetBy(nowUtc) ? f : null;
        var sevenDay = latest.SevenDay is { } s && !s.HasResetBy(nowUtc) ? s : null;

        if (latest.IsLimitReached)
        {
            var resetAt = new[] { latest.FiveHour?.ResetsAtUtc, latest.SevenDay?.ResetsAtUtc }
                .Where(r => r is not null && r > nowUtc)
                .Min();
            if (resetAt is not null || (fiveHour is null && sevenDay is null && latest.CapturedAtUtc > nowUtc.AddHours(-5)))
            {
                return Pause(resetAt ?? latest.CapturedAtUtc.AddHours(5), "The provider reported that a usage limit is reached.");
            }
        }

        if (fiveHour is not null && fiveHour.Utilization >= FiveHourCeiling)
        {
            return Pause(fiveHour.ResetsAtUtc ?? nowUtc.AddHours(1),
                $"5-hour utilization {fiveHour.Percent:0}% reached the ceiling of {FiveHourCeiling * 100:0}%.");
        }

        if (sevenDay is not null && sevenDay.Utilization >= WeeklyCeiling)
        {
            return Pause(sevenDay.ResetsAtUtc ?? nowUtc.AddDays(1),
                $"Weekly utilization {sevenDay.Percent:0}% reached the ceiling of {WeeklyCeiling * 100:0}%.");
        }

        return new QuotaDecision(QuotaDecisionKind.Allow, null, "Within the configured ceilings.", fiveHour is not null || sevenDay is not null);
    }

    private QuotaDecision Pause(DateTime resetAtUtc, string reason) =>
        new(QuotaDecisionKind.Pause, resetAtUtc + ResumeDelay, reason, true);
}
