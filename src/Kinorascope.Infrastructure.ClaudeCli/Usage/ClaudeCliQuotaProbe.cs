using Kinorascope.Application.Analysis;
using Kinorascope.Application.Usage;
using Kinorascope.Domain.Usage;
using Kinorascope.Infrastructure.ClaudeCli.Execution;

namespace Kinorascope.Infrastructure.ClaudeCli.Usage;

/// <summary>
/// Refreshes the quota with a minimal call: there is no CLI command that reports usage, but every
/// <c>stream-json</c> run emits a <c>rate_limit_event</c>. Haiku with a one-line system prompt costs ~430 input tokens.
/// </summary>
/// <param name="runner">CLI runner.</param>
public sealed class ClaudeCliQuotaProbe(ClaudeCliRunner runner) : IAiQuotaProbe
{
    /// <summary>The model used for pings.</summary>
    internal const string PingModel = "haiku";

    /// <inheritdoc />
    public async Task<QuotaPingResult> PingAsync(CancellationToken cancellationToken)
    {
        var call = CreatePingCall();
        var run = await runner.RunAsync(call, cancellationToken).ConfigureAwait(false);
        var trace = AiCallTrace.Create(
            call.Model, call.Effort, "Text", false, null, call.PromptText ?? string.Empty, [],
            run.Transcript.Result?.ResultText ?? run.ErrorMessage);
        return new QuotaPingResult(run.ToReport() is { } report ? report with { Trace = trace } : null, run.Failure, run.ErrorMessage);
    }

    /// <summary>Creates the ping call (also used by the health self-test).</summary>
    /// <param name="jsonSchema">Optional schema, to verify structured output as well.</param>
    /// <returns>The call.</returns>
    internal static ClaudeCliCall CreatePingCall(string? jsonSchema = null) =>
        new(
            PingModel,
            null,
            "Reply with OK.",
            jsonSchema,
            "Reply with OK.",
            null,
            string.Empty,
            [],
            TimeSpan.FromSeconds(60),
            QuotaSnapshotSource.Ping);
}
