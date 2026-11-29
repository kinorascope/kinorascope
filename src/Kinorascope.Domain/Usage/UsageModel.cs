using Kinorascope.Domain.Analysis;
using Kinorascope.Domain.Common;

namespace Kinorascope.Domain.Usage;

/// <summary>Utilisation of one rolling subscription window.</summary>
/// <param name="Utilization">Fraction used, 0–1 (0.35 = 35 %).</param>
/// <param name="ResetsAtUtc">When the window resets (UTC), when reported.</param>
public sealed record QuotaWindow(double Utilization, DateTime? ResetsAtUtc)
{
    /// <summary>Gets the utilisation in percent (0–100).</summary>
    public double Percent => Utilization * 100.0;

    /// <summary>Returns whether the window has already reset at the given time (the utilisation is then stale).</summary>
    /// <param name="nowUtc">Current time (UTC).</param>
    /// <returns><see langword="true"/> when the reset time has passed.</returns>
    public bool HasResetBy(DateTime nowUtc) => ResetsAtUtc is { } reset && reset <= nowUtc;
}

/// <summary>Where a quota snapshot came from.</summary>
public enum QuotaSnapshotSource
{
    /// <summary>A <c>rate_limit_event</c> of an analysis call.</summary>
    RateLimitEvent = 0,

    /// <summary>Parsed from a "limit reached" error text.</summary>
    LimitErrorText = 1,

    /// <summary>A <c>rate_limit_event</c> of a minimal ping call.</summary>
    Ping = 2,
}

/// <summary>
/// The subscription quota at one moment: 5-hour and weekly (7-day) windows. The quota is shared with
/// the user's own Claude usage.
/// </summary>
public sealed class QuotaSnapshot : Entity<QuotaSnapshotId>
{
    private QuotaSnapshot(
        QuotaSnapshotId id, DateTime capturedAtUtc, QuotaWindow? fiveHour, QuotaWindow? sevenDay, string? status,
        string? rateLimitType, QuotaSnapshotSource source, bool isLimitReached)
        : base(id)
    {
        CapturedAtUtc = capturedAtUtc;
        FiveHour = fiveHour;
        SevenDay = sevenDay;
        Status = status;
        RateLimitType = rateLimitType;
        Source = source;
        IsLimitReached = isLimitReached;
    }

    /// <summary>Constructor used only by the persistence layer.</summary>
    private QuotaSnapshot()
    {
    }

    /// <summary>Gets when the snapshot was taken (UTC).</summary>
    public DateTime CapturedAtUtc { get; private set; }

    /// <summary>Gets the 5-hour window, when reported.</summary>
    public QuotaWindow? FiveHour { get; private set; }

    /// <summary>Gets the weekly (7-day) window, when reported.</summary>
    public QuotaWindow? SevenDay { get; private set; }

    /// <summary>Gets the raw status reported by the CLI (e.g. <c>allowed</c>).</summary>
    public string? Status { get; private set; }

    /// <summary>Gets the raw rate-limit type reported by the CLI (e.g. <c>five_hour</c>).</summary>
    public string? RateLimitType { get; private set; }

    /// <summary>Gets where the snapshot came from.</summary>
    public QuotaSnapshotSource Source { get; private set; }

    /// <summary>Gets a value indicating whether the provider reported that a limit is reached.</summary>
    public bool IsLimitReached { get; private set; }

    /// <summary>Creates a snapshot.</summary>
    /// <param name="capturedAtUtc">Capture time (UTC).</param>
    /// <param name="fiveHour">5-hour window.</param>
    /// <param name="sevenDay">Weekly window.</param>
    /// <param name="status">Raw status.</param>
    /// <param name="rateLimitType">Raw rate-limit type.</param>
    /// <param name="source">Origin of the snapshot.</param>
    /// <param name="isLimitReached">Whether a limit is reached.</param>
    /// <returns>The snapshot.</returns>
    public static QuotaSnapshot Capture(
        DateTime capturedAtUtc, QuotaWindow? fiveHour, QuotaWindow? sevenDay, string? status, string? rateLimitType,
        QuotaSnapshotSource source, bool isLimitReached) =>
        // Per-user copies: EF Core owned types must not share instances (between the two windows or with usage records).
        new(QuotaSnapshotId.New(), Guard.Utc(capturedAtUtc, nameof(capturedAtUtc)), fiveHour is null ? null : fiveHour with { },
            sevenDay is null ? null : sevenDay with { }, status,
            rateLimitType, source, isLimitReached);
}

/// <summary>Why an AI call was made.</summary>
public enum AiCallPurpose
{
    /// <summary>First quality assessment of an item.</summary>
    Assessment = 0,

    /// <summary>Re-assessment with another (stronger) model.</summary>
    SecondOpinion = 1,

    /// <summary>Minimal call to refresh the quota snapshot.</summary>
    Ping = 2,

    /// <summary>CLI compatibility self-test.</summary>
    SelfTest = 3,
}

/// <summary>Tokens consumed by one AI call.</summary>
/// <param name="InputTokens">Uncached input tokens.</param>
/// <param name="CacheReadTokens">Input tokens read from the prompt cache.</param>
/// <param name="CacheWriteTokens">Input tokens written to the prompt cache.</param>
/// <param name="OutputTokens">Output tokens (including thinking).</param>
/// <param name="ThinkingTokens">Thinking tokens (subset of output).</param>
public sealed record TokenUsage(long InputTokens, long CacheReadTokens, long CacheWriteTokens, long OutputTokens, long ThinkingTokens)
{
    /// <summary>Gets an empty usage.</summary>
    public static TokenUsage None { get; } = new(0, 0, 0, 0, 0);

    /// <summary>Gets the tokens that occupied the context window (all input kinds).</summary>
    public long ContextTokens => InputTokens + CacheReadTokens + CacheWriteTokens;

    /// <summary>Gets the total of context and output tokens.</summary>
    public long TotalTokens => ContextTokens + OutputTokens;
}

/// <summary>One image sent to the AI, as recorded in an <see cref="AiCallTrace"/>.</summary>
/// <param name="Kind">Sampled frame or native crop.</param>
/// <param name="Index">1-based index of the frame within its kind.</param>
/// <param name="TimestampSeconds">Position in the source (seconds).</param>
/// <param name="Width">Pixel width of the image actually sent (after downscaling), when known.</param>
/// <param name="Height">Pixel height of the image actually sent, when known.</param>
/// <param name="Bytes">JPEG size in bytes.</param>
public sealed record AiImageTrace(FrameKind Kind, int Index, double TimestampSeconds, int? Width, int? Height, long Bytes);

/// <summary>
/// Exactly what one AI call sent and received: requested model and effort, image transport, whether title and year
/// were included, the text block, the images and the raw answer (structured output, text or error). Kept with every usage
/// record — also for failed calls — so the analysis can later be replayed, audited and used to build cheaper algorithms.
/// </summary>
/// <param name="RequestedModel">Model alias as requested (the resolved id is on the usage record).</param>
/// <param name="Effort">Effort level, if set.</param>
/// <param name="Transport">Image transport (<c>Base64StreamJson</c>, <c>FilePathReadTool</c>, <c>Text</c>).</param>
/// <param name="TitleIncluded">Whether title and year were sent.</param>
/// <param name="AnalysisId">The quality analysis whose frames were sent.</param>
/// <param name="PromptText">The text block sent with the images (the rubric is identified by the prompt version).</param>
/// <param name="Images">The images sent, in order.</param>
/// <param name="Response">The raw answer: structured output JSON, result text or error text (truncated to 16k characters).</param>
public sealed record AiCallTrace(
    string RequestedModel,
    string? Effort,
    string Transport,
    bool TitleIncluded,
    Guid? AnalysisId,
    string PromptText,
    IReadOnlyList<AiImageTrace> Images,
    string? Response)
{
    /// <summary>Maximum stored length of <see cref="Response"/> and <see cref="PromptText"/>.</summary>
    public const int MaximumTextLength = 16_000;

    /// <summary>Creates a trace, truncating long texts.</summary>
    /// <param name="requestedModel">Model alias as requested.</param>
    /// <param name="effort">Effort level.</param>
    /// <param name="transport">Image transport.</param>
    /// <param name="titleIncluded">Whether title and year were sent.</param>
    /// <param name="analysisId">The analysis whose frames were sent.</param>
    /// <param name="promptText">The text block.</param>
    /// <param name="images">The images.</param>
    /// <param name="response">The raw answer.</param>
    /// <returns>The trace.</returns>
    public static AiCallTrace Create(
        string requestedModel, string? effort, string transport, bool titleIncluded, Guid? analysisId, string promptText,
        IReadOnlyList<AiImageTrace> images, string? response) =>
        new(requestedModel, effort, transport, titleIncluded, analysisId, Truncate(promptText) ?? string.Empty, images ?? [], Truncate(response));

    private static string? Truncate(string? text) =>
        text is { Length: > MaximumTextLength } ? text[..MaximumTextLength] + "…" : text;
}

/// <summary>
/// One AI call with its token usage, list-price equivalent, duration, the quota at its start and the full
/// trace of what was sent and received.
/// </summary>
public sealed class AiUsageRecord : Entity<AiUsageRecordId>
{
    private AiUsageRecord(AiUsageRecordId id)
        : base(id)
    {
        Model = string.Empty;
        Tokens = TokenUsage.None;
    }

    /// <summary>Constructor used only by the persistence layer.</summary>
    private AiUsageRecord()
    {
        Model = string.Empty;
        Tokens = TokenUsage.None;
    }

    /// <summary>Gets when the call started (UTC).</summary>
    public DateTime StartedAtUtc { get; private set; }

    /// <summary>Gets why the call was made.</summary>
    public AiCallPurpose Purpose { get; private set; }

    /// <summary>Gets the resolved model id.</summary>
    public string Model { get; private set; }

    /// <summary>Gets the rubric/schema version (assessments only).</summary>
    public string? PromptVersion { get; private set; }

    /// <summary>Gets the assessed item (assessments only).</summary>
    public MediaItemId? MediaItemId { get; private set; }

    /// <summary>Gets the consumed tokens.</summary>
    public TokenUsage Tokens { get; private set; }

    /// <summary>Gets the model's context window size in tokens, when reported.</summary>
    public long? ContextWindow { get; private set; }

    /// <summary>Gets what the call would have cost on the pay-as-you-go API (list price, USD).</summary>
    public double? ListCostUsd { get; private set; }

    /// <summary>Gets the wall-clock duration in milliseconds.</summary>
    public long DurationMs { get; private set; }

    /// <summary>Gets the number of model turns.</summary>
    public int Turns { get; private set; }

    /// <summary>Gets a value indicating whether the call succeeded.</summary>
    public bool Succeeded { get; private set; }

    /// <summary>Gets the error message of a failed call.</summary>
    public string? ErrorMessage { get; private set; }

    /// <summary>Gets the 5-hour window at the start of the call, when reported.</summary>
    public QuotaWindow? FiveHourAtStart { get; private set; }

    /// <summary>Gets the weekly window at the start of the call, when reported.</summary>
    public QuotaWindow? SevenDayAtStart { get; private set; }

    /// <summary>Gets what was sent and received; <see langword="null"/> for calls recorded before it existed.</summary>
    public AiCallTrace? Trace { get; private set; }

    /// <summary>Gets the provider that made the call (Claude Code for every call recorded before the Anthropic API existed).</summary>
    public ServiceId Provider { get; private set; } = ServiceId.ClaudeCode;

    /// <summary>Gets the share of the context window that the call used (0–1), when known.</summary>
    public double? ContextUsedFraction => ContextWindow is > 0 ? (double)Tokens.ContextTokens / ContextWindow.Value : null;

    /// <summary>Records a call.</summary>
    /// <param name="startedAtUtc">Start time (UTC).</param>
    /// <param name="purpose">Why the call was made.</param>
    /// <param name="model">Resolved model id (or the requested alias when unknown).</param>
    /// <param name="promptVersion">Rubric/schema version.</param>
    /// <param name="mediaItemId">Assessed item.</param>
    /// <param name="tokens">Consumed tokens.</param>
    /// <param name="contextWindow">Context window size.</param>
    /// <param name="listCostUsd">List-price equivalent.</param>
    /// <param name="durationMs">Duration in milliseconds.</param>
    /// <param name="turns">Model turns.</param>
    /// <param name="succeeded">Whether the call succeeded.</param>
    /// <param name="errorMessage">Error message of a failed call.</param>
    /// <param name="fiveHourAtStart">5-hour window at the start.</param>
    /// <param name="sevenDayAtStart">Weekly window at the start.</param>
    /// <param name="trace">What was sent and received.</param>
    /// <param name="provider">The provider (<see langword="null"/> = Claude Code).</param>
    /// <returns>The record.</returns>
    public static AiUsageRecord Create(
        DateTime startedAtUtc,
        AiCallPurpose purpose,
        string model,
        string? promptVersion,
        MediaItemId? mediaItemId,
        TokenUsage tokens,
        long? contextWindow,
        double? listCostUsd,
        long durationMs,
        int turns,
        bool succeeded,
        string? errorMessage,
        QuotaWindow? fiveHourAtStart,
        QuotaWindow? sevenDayAtStart,
        AiCallTrace? trace = null,
        ServiceId? provider = null) =>
        new(AiUsageRecordId.New())
        {
            StartedAtUtc = Guard.Utc(startedAtUtc, nameof(startedAtUtc)),
            Purpose = purpose,
            Model = Guard.NotBlank(model, nameof(model)),
            PromptVersion = promptVersion,
            MediaItemId = mediaItemId,
            Tokens = (tokens ?? TokenUsage.None) with { }, // per-user copy: TokenUsage.None is a shared static instance
            ContextWindow = contextWindow,
            ListCostUsd = listCostUsd,
            DurationMs = Guard.NotNegative(durationMs, nameof(durationMs)),
            Turns = turns,
            Succeeded = succeeded,
            ErrorMessage = string.IsNullOrWhiteSpace(errorMessage) ? null : errorMessage.Trim(),
            // Copies: the same window instances also belong to the quota snapshot of the call, and EF Core owned types must not
            // share instances between two users.
            FiveHourAtStart = fiveHourAtStart is null ? null : fiveHourAtStart with { },
            SevenDayAtStart = sevenDayAtStart is null ? null : sevenDayAtStart with { },
            Trace = trace,
            Provider = provider ?? ServiceId.ClaudeCode,
        };
}
