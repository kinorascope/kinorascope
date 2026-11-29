using Kinorascope.Application.Usage;

namespace Kinorascope.Application.Analysis;

/// <summary>
/// Claude Code's quota ping and health check where its adapter is not built in (the Store edition, tools that only capture frames) — and an
/// assessor that is never configured. Every call fails with <see cref="AiFailureKind.ProviderUnavailable"/>.
/// </summary>
public sealed class UnavailableAiProvider : IVisionQualityAssessor, IAiQuotaProbe, IAiProviderHealthCheck
{
    private const string Message = "No AI provider is registered.";

    /// <inheritdoc />
    public Kinorascope.Domain.Common.ServiceId Service { get; } = new("none");

    /// <inheritdoc />
    public bool IsConfigured => false;

    /// <inheritdoc />
    public string PromptVersion => "none";

    /// <inheritdoc />
    public Task<VisionAssessmentOutcome> AssessAsync(VisionAssessmentRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(VisionAssessmentOutcome.Fail(AiFailureKind.ProviderUnavailable, Message));

    /// <inheritdoc />
    public Task<QuotaPingResult> PingAsync(CancellationToken cancellationToken) =>
        Task.FromResult(new QuotaPingResult(null, AiFailureKind.ProviderUnavailable, Message));

    /// <inheritdoc />
    public Task<ProviderHealth> CheckAsync(bool runSelfTest, CancellationToken cancellationToken) =>
        Task.FromResult(new ProviderHealth(false, null, null, false, null, null, null, [Message]));
}
