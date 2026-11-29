using Kinorascope.Domain.Analysis;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Common;
using Kinorascope.Domain.Usage;

namespace Kinorascope.Application.Analysis;

/// <summary>One image sent to the AI.</summary>
/// <param name="AbsolutePath">Absolute JPEG path in the frame store.</param>
/// <param name="Kind">Sampled frame or native crop.</param>
/// <param name="Index">1-based index.</param>
/// <param name="Timestamp">Position in the source.</param>
public sealed record VisionImage(string AbsolutePath, FrameKind Kind, int Index, TimeSpan Timestamp);

/// <summary>Technical context sent together with the frames.</summary>
/// <param name="Title">Title (only when the user allows it and the parser is confident).</param>
/// <param name="Year">Year (same rule as the title).</param>
/// <param name="LibraryKind">Movies or series.</param>
/// <param name="Container">Container.</param>
/// <param name="Codec">Video codec.</param>
/// <param name="Width">Width.</param>
/// <param name="Height">Height.</param>
/// <param name="FrameRate">Frame rate.</param>
/// <param name="BitrateKbps">Overall bitrate in kbps.</param>
/// <param name="BitsPerPixel">Bits per pixel per frame.</param>
/// <param name="DurationMinutes">Total duration in minutes.</param>
/// <param name="HdrFormat">HDR format.</param>
/// <param name="FramesTonemapped"><see langword="true"/> when the frames were converted from HDR.</param>
/// <param name="PartCount">Number of parts.</param>
public sealed record VisionMetadata(
    string? Title,
    int? Year,
    LibraryKind LibraryKind,
    string Container,
    string Codec,
    int Width,
    int Height,
    double FrameRate,
    long? BitrateKbps,
    double? BitsPerPixel,
    double? DurationMinutes,
    HdrFormat HdrFormat,
    bool FramesTonemapped,
    int PartCount);

/// <summary>Request for one AI assessment.</summary>
/// <param name="MediaItemId">Assessed item.</param>
/// <param name="ModelAlias">Model alias or id.</param>
/// <param name="Effort">Effort level.</param>
/// <param name="Images">Images (sampled frames first, then crops).</param>
/// <param name="Metadata">Technical context.</param>
/// <param name="Purpose">Assessment or second opinion.</param>
/// <param name="AnalysisId">The analysis whose frames are sent (recorded in the call trace).</param>
public sealed record VisionAssessmentRequest(
    MediaItemId MediaItemId,
    string ModelAlias,
    string Effort,
    IReadOnlyList<VisionImage> Images,
    VisionMetadata Metadata,
    AiCallPurpose Purpose,
    QualityAnalysisId? AnalysisId = null);

/// <summary>Structured AI answer.</summary>
/// <param name="Score">Score 0.0–10.0.</param>
/// <param name="SourceType">Source classification.</param>
/// <param name="Confidence">Confidence 0–1.</param>
/// <param name="Flags">Visual flags.</param>
/// <param name="Reason">Short reason.</param>
/// <param name="FrameNotes">Per-frame notes.</param>
/// <param name="ModelId">Resolved model id.</param>
/// <param name="PromptVersion">Rubric/schema version.</param>
public sealed record VisionVerdict(
    double Score,
    SourceType SourceType,
    double Confidence,
    QualityFlags Flags,
    string Reason,
    IReadOnlyList<FrameNote> FrameNotes,
    string ModelId,
    string PromptVersion);

/// <summary>Accounting of one AI call: tokens, context, list-price equivalent, duration and quota.</summary>
/// <param name="StartedAtUtc">Start time (UTC).</param>
/// <param name="Model">Resolved model id (or the requested alias).</param>
/// <param name="Tokens">Token usage.</param>
/// <param name="ContextWindow">Context window size.</param>
/// <param name="ListCostUsd">List-price equivalent.</param>
/// <param name="DurationMs">Duration.</param>
/// <param name="Turns">Model turns.</param>
/// <param name="Quota">Quota snapshot reported during the call, if any.</param>
/// <param name="Trace">What was sent and received, when the provider records it.</param>
/// <param name="Provider">The provider that made the call (<see langword="null"/> = Claude Code, the first one).</param>
public sealed record AiCallReport(
    DateTime StartedAtUtc,
    string Model,
    TokenUsage Tokens,
    long? ContextWindow,
    double? ListCostUsd,
    long DurationMs,
    int Turns,
    QuotaSnapshot? Quota,
    AiCallTrace? Trace = null,
    ServiceId? Provider = null);

/// <summary>Why an AI call failed.</summary>
public enum AiFailureKind
{
    /// <summary>A subscription limit is reached; retry after the reset.</summary>
    QuotaLimitReached = 0,

    /// <summary>The call exceeded the timeout.</summary>
    Timeout = 1,

    /// <summary>The CLI is missing, not logged in or incompatible.</summary>
    ProviderUnavailable = 2,

    /// <summary>The answer could not be parsed or failed schema validation.</summary>
    InvalidOutput = 3,

    /// <summary>The provider returned an error.</summary>
    ProviderError = 4,

    /// <summary>The call was cancelled.</summary>
    Cancelled = 5,
}

/// <summary>Outcome of an AI assessment: a verdict or a typed failure, always with the call accounting when available.</summary>
public sealed record VisionAssessmentOutcome
{
    private VisionAssessmentOutcome(VisionVerdict? verdict, AiFailureKind? failure, string? errorMessage, AiCallReport? report, DateTime? retryAfterUtc)
    {
        Verdict = verdict;
        Failure = failure;
        ErrorMessage = errorMessage;
        Report = report;
        RetryAfterUtc = retryAfterUtc;
    }

    /// <summary>Gets the verdict of a successful call.</summary>
    public VisionVerdict? Verdict { get; }

    /// <summary>Gets the failure kind of a failed call.</summary>
    public AiFailureKind? Failure { get; }

    /// <summary>Gets the error message of a failed call.</summary>
    public string? ErrorMessage { get; }

    /// <summary>Gets the call accounting, when the CLI produced one.</summary>
    public AiCallReport? Report { get; }

    /// <summary>Gets when to retry after a quota failure (UTC).</summary>
    public DateTime? RetryAfterUtc { get; }

    /// <summary>Gets a value indicating whether the call produced a verdict.</summary>
    public bool IsSuccess => Verdict is not null;

    /// <summary>Creates a success.</summary>
    /// <param name="verdict">The verdict.</param>
    /// <param name="report">The call accounting.</param>
    /// <returns>The outcome.</returns>
    public static VisionAssessmentOutcome Success(VisionVerdict verdict, AiCallReport report) =>
        new(verdict ?? throw new ArgumentNullException(nameof(verdict)), null, null, report, null);

    /// <summary>Creates a failure.</summary>
    /// <param name="failure">Failure kind.</param>
    /// <param name="errorMessage">Message.</param>
    /// <param name="report">Call accounting, if any.</param>
    /// <param name="retryAfterUtc">Retry time for quota failures.</param>
    /// <returns>The outcome.</returns>
    public static VisionAssessmentOutcome Fail(AiFailureKind failure, string errorMessage, AiCallReport? report = null, DateTime? retryAfterUtc = null) =>
        new(null, failure, errorMessage, report, retryAfterUtc);
}

/// <summary>
/// Rates the picture quality of an item from its frames. Every AI provider registers one (Claude Code, the Anthropic API); the handler
/// takes them in the user's order through <see cref="AiProviders"/>.
/// </summary>
public interface IVisionQualityAssessor
{
    /// <summary>Gets the provider (its service).</summary>
    ServiceId Service { get; }

    /// <summary>
    /// Gets a value indicating whether the provider can be asked at all, from a cheap check without a call — the API has a key and the
    /// user's consent; Claude Code always says yes (its readiness shows only when it is called).
    /// </summary>
    bool IsConfigured { get; }

    /// <summary>Gets the current rubric/schema version.</summary>
    string PromptVersion { get; }

    /// <summary>Assesses one item.</summary>
    /// <param name="request">Frames and context.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The outcome (never throws for provider failures).</returns>
    Task<VisionAssessmentOutcome> AssessAsync(VisionAssessmentRequest request, CancellationToken cancellationToken);
}
