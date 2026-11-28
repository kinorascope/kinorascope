using Kinorascope.Application.Usage;

namespace Kinorascope.Application.Analysis;

/// <summary>
/// Default AI provider used when no adapter is registered (e.g. tools that only capture frames). Every call fails
/// with <see cref="AiFailureKind.ProviderUnavailable"/>; the Claude CLI adapter replaces it.
/// </summary>
public sealed class UnavailableAiProvider : IVisionQualityAssessor, IAiQuotaProbe, IAiProviderHealthCheck
{
    private const string Message = "No AI provider is registered.";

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
