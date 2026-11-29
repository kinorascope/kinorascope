using Microsoft.Extensions.Logging;
using Kinorascope.Application.Analysis;
using Kinorascope.Domain.Common;
using Kinorascope.Domain.Usage;

namespace Kinorascope.Application.Usage;

/// <summary>Persists the accounting of every AI call and forwards quota snapshots to the <see cref="QuotaTracker"/>.</summary>
/// <param name="usage">Usage repository.</param>
/// <param name="tracker">The quota tracker.</param>
/// <param name="logger">Logger.</param>
public sealed class UsageRecorder(IUsageRepository usage, QuotaTracker tracker, ILogger<UsageRecorder> logger)
{
    /// <summary>Records one call (the caller saves the unit of work).</summary>
    /// <param name="report">Call accounting.</param>
    /// <param name="purpose">Why the call was made.</param>
    /// <param name="promptVersion">Rubric/schema version.</param>
    /// <param name="mediaItemId">Assessed item.</param>
    /// <param name="succeeded">Whether the call produced a result.</param>
    /// <param name="errorMessage">Error message of a failed call.</param>
    /// <returns>The stored record.</returns>
    public AiUsageRecord Record(
        AiCallReport report, AiCallPurpose purpose, string? promptVersion, MediaItemId? mediaItemId, bool succeeded, string? errorMessage)
    {
        ArgumentNullException.ThrowIfNull(report);
        var record = AiUsageRecord.Create(
            report.StartedAtUtc,
            purpose,
            report.Model,
            promptVersion,
            mediaItemId,
            report.Tokens,
            report.ContextWindow,
            report.ListCostUsd,
            report.DurationMs,
            report.Turns,
            succeeded,
            errorMessage,
            report.Quota?.FiveHour,
            report.Quota?.SevenDay,
            report.Trace,
            report.Provider);
        usage.Add(record);

        if (report.Quota is { } snapshot)
        {
            usage.Add(snapshot);
            tracker.Record(snapshot);
        }

        logger.LogDebug(
            "AI call {Purpose} on {Model}: {ContextTokens} context tokens, {OutputTokens} output tokens, {DurationMs} ms, 5h {FiveHour:P0}, week {Weekly:P0}",
            purpose, report.Model, report.Tokens.ContextTokens, report.Tokens.OutputTokens, report.DurationMs,
            report.Quota?.FiveHour?.Utilization, report.Quota?.SevenDay?.Utilization);
        return record;
    }

    /// <summary>Records a snapshot that did not come with a call report (e.g. parsed from a limit error text).</summary>
    /// <param name="snapshot">The snapshot.</param>
    public void Record(QuotaSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        usage.Add(snapshot);
        tracker.Record(snapshot);
    }
}
