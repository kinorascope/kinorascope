using Kinorascope.Application.Analysis;
using Kinorascope.Domain.Usage;

namespace Kinorascope.Application.Usage;

/// <summary>Persistence of AI usage records and quota snapshots.</summary>
public interface IUsageRepository
{
    /// <summary>Adds a usage record.</summary>
    /// <param name="record">The record.</param>
    void Add(AiUsageRecord record);

    /// <summary>Adds a quota snapshot.</summary>
    /// <param name="snapshot">The snapshot.</param>
    void Add(QuotaSnapshot snapshot);

    /// <summary>Loads the latest quota snapshot.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The snapshot, or <see langword="null"/>.</returns>
    Task<QuotaSnapshot?> GetLatestSnapshotAsync(CancellationToken cancellationToken);

    /// <summary>Loads quota snapshots since a time, oldest first.</summary>
    /// <param name="sinceUtc">Lower bound (UTC).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The snapshots.</returns>
    Task<IReadOnlyList<QuotaSnapshot>> GetSnapshotsSinceAsync(DateTime sinceUtc, CancellationToken cancellationToken);

    /// <summary>Loads usage records since a time, oldest first.</summary>
    /// <param name="sinceUtc">Lower bound (UTC).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The records.</returns>
    Task<IReadOnlyList<AiUsageRecord>> GetRecordsSinceAsync(DateTime sinceUtc, CancellationToken cancellationToken);

    /// <summary>Sums one provider's calls since a time: their cost and tokens (the API's spending limits).</summary>
    /// <param name="provider">The provider.</param>
    /// <param name="sinceUtc">Lower bound (UTC).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The totals.</returns>
    Task<UsageTotals> GetTotalsAsync(Kinorascope.Domain.Common.ServiceId provider, DateTime sinceUtc, CancellationToken cancellationToken);

    /// <summary>Loads the most recent usage records, newest first.</summary>
    /// <param name="count">Maximum number.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The records.</returns>
    Task<IReadOnlyList<AiUsageRecord>> GetRecentRecordsAsync(int count, CancellationToken cancellationToken);
}

/// <summary>The result of a test of the user's Anthropic API key.</summary>
/// <param name="IsValid">Whether the API accepted it.</param>
/// <param name="Message">What to tell the user.</param>
public sealed record ApiKeyTestResult(bool IsValid, string Message);

/// <summary>Tests an Anthropic API key with a free call (the list of models) — Settings' <i>Test key</i>.</summary>
public interface IApiKeyTester
{
    /// <summary>Tests the stored key or a key the user typed.</summary>
    /// <param name="candidateKey">The typed key, or <see langword="null"/> for the stored one.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The result.</returns>
    Task<ApiKeyTestResult> TestAsync(string? candidateKey, CancellationToken cancellationToken);
}

/// <summary>Makes a minimal AI call only to obtain a fresh quota snapshot.</summary>
public interface IAiQuotaProbe
{
    /// <summary>Runs a ping call.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The call accounting (with the quota snapshot when the provider reported one), or a failure outcome.</returns>
    Task<QuotaPingResult> PingAsync(CancellationToken cancellationToken);
}

/// <summary>Result of a ping: the accounting, or a failure message.</summary>
/// <param name="Report">Call accounting, when the call ran.</param>
/// <param name="Failure">Failure kind, when it failed.</param>
/// <param name="ErrorMessage">Error message, when it failed.</param>
public sealed record QuotaPingResult(AiCallReport? Report, AiFailureKind? Failure, string? ErrorMessage);

/// <summary>Health of the AI provider.</summary>
/// <param name="IsAvailable"><see langword="true"/> when the CLI can be used.</param>
/// <param name="ExecutablePath">Resolved CLI path.</param>
/// <param name="Version">CLI version.</param>
/// <param name="IsLoggedIn">Login state.</param>
/// <param name="AuthMethod">Authentication method (e.g. <c>claude.ai</c>).</param>
/// <param name="SubscriptionType">Subscription type (e.g. <c>max</c>).</param>
/// <param name="SelfTestPassed">Result of the compatibility self-test, when run.</param>
/// <param name="Messages">Explanations and guidance.</param>
/// <param name="SignedOut">
/// <see langword="true"/> only when the CLI itself said it is not signed in (not when the check failed or the CLI is missing).
/// </param>
public sealed record ProviderHealth(
    bool IsAvailable,
    string? ExecutablePath,
    string? Version,
    bool IsLoggedIn,
    string? AuthMethod,
    string? SubscriptionType,
    bool? SelfTestPassed,
    IReadOnlyList<string> Messages,
    bool SignedOut = false);

/// <summary>Checks that the AI provider is installed, logged in and compatible.</summary>
public interface IAiProviderHealthCheck
{
    /// <summary>Runs the check.</summary>
    /// <param name="runSelfTest">Also run the compatibility self-test (one small call).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The health report.</returns>
    Task<ProviderHealth> CheckAsync(bool runSelfTest, CancellationToken cancellationToken);
}
