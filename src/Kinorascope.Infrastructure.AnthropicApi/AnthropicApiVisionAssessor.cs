using System.Diagnostics;
using Anthropic.Exceptions;
using Anthropic.Models.Messages;
using Microsoft.Extensions.Logging;
using Kinorascope.Application.Abstractions;
using Kinorascope.Application.Analysis;
using Kinorascope.Application.Settings;
using Kinorascope.Application.Usage;
using Kinorascope.Domain.Common;
using Kinorascope.Domain.Usage;
using Kinorascope.Infrastructure.Vision;
using Kinorascope.Infrastructure.Vision.Prompts;

namespace Kinorascope.Infrastructure.AnthropicApi;

/// <summary>
/// Rates an item through the Anthropic Messages API with the user's own key: the same rubric, frames, text and verdict schema
/// as Claude Code; the cost of the call from the tokens the API reports and the price list (<see cref="ApiModels"/>). Nothing is sent
/// without a key or without the user's consent to send frames to Claude. Never logs the key or the frames.
/// </summary>
/// <param name="clients">The key and the SDK client.</param>
/// <param name="settings">Settings (consent, effort, timeout).</param>
/// <param name="clock">Clock.</param>
/// <param name="logger">Logger.</param>
public sealed class AnthropicApiVisionAssessor(
    AnthropicApiClients clients, ISettingsStore settings, IClock clock, ILogger<AnthropicApiVisionAssessor> logger) : IVisionQualityAssessor
{
    /// <summary>The message of a call without a key.</summary>
    public const string NoKeyMessage = "No Anthropic API key is set (Settings → Claude & quota).";

    /// <summary>The message of a call without the user's consent.</summary>
    public const string NoConsentMessage = "Claude is off: you have not agreed to send frames to Claude (Settings → Claude & quota).";

    /// <summary>The context window of the models the API is asked for (1M tokens).</summary>
    private const long ContextWindow = 1_000_000;

    /// <inheritdoc />
    public ServiceId Service => ServiceId.AnthropicApi;

    /// <inheritdoc />
    public bool IsConfigured => clients.CurrentKey() is not null && ClaudeConsentPolicy.IsGiven(settings.Current.Claude);

    /// <inheritdoc />
    public string PromptVersion => PromptLibrary.CurrentVersion;

    /// <inheritdoc />
    public async Task<VisionAssessmentOutcome> AssessAsync(VisionAssessmentRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Images.Count == 0)
        {
            return VisionAssessmentOutcome.Fail(AiFailureKind.InvalidOutput, "No frames to assess.");
        }

        var claude = settings.Current.Claude;
        if (!ClaudeConsentPolicy.IsGiven(claude))
        {
            return VisionAssessmentOutcome.Fail(AiFailureKind.ProviderUnavailable, NoConsentMessage);
        }

        if (clients.CurrentKey() is not { } key)
        {
            return VisionAssessmentOutcome.Fail(AiFailureKind.ProviderUnavailable, NoKeyMessage);
        }

        MessageCreateParams parameters;
        string text;
        IReadOnlyList<AiImageTrace> images;
        try
        {
            (parameters, text) = AnthropicApiRequest.Build(request, File.ReadAllBytes, claude.Effort);
            images = ImageTraces.Describe(request.Images);
        }
        catch (IOException ex)
        {
            logger.LogWarning(ex, "Frames of item {ItemId} cannot be read", request.MediaItemId);
            return VisionAssessmentOutcome.Fail(AiFailureKind.InvalidOutput, $"Frames cannot be read: {ex.Message}");
        }

        var modelId = ApiModels.Resolve(request.ModelAlias);
        var trace = (string? response) => AiCallTrace.Create(
            request.ModelAlias, request.Effort, "AnthropicApi", request.Metadata.Title is not null, request.AnalysisId?.Value, text, images, response);
        var started = clock.UtcNow;
        var stopwatch = Stopwatch.StartNew();
        Message message;
        try
        {
            var client = clients.For(key, TimeSpan.FromSeconds(Math.Max(30, claude.TimeoutSeconds)));
            message = await client.Messages.Create(parameters, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return VisionAssessmentOutcome.Fail(AiFailureKind.Cancelled, "The assessment was cancelled.");
        }
        catch (Exception ex) when (Classify(ex) is { } failure)
        {
            logger.LogWarning("The Anthropic API call for item {ItemId} failed: {Failure} {Error}", request.MediaItemId, failure.Kind, failure.Message);
            return VisionAssessmentOutcome.Fail(failure.Kind, failure.Message, Report(started, modelId, TokenUsage.None, 0, stopwatch, trace(failure.Message)));
        }

        var usage = message.Usage;
        var tokens = new TokenUsage(
            usage.InputTokens,
            usage.CacheReadInputTokens ?? 0,
            usage.CacheCreationInputTokens ?? 0,
            usage.OutputTokens,
            usage.OutputTokensDetails?.ThinkingTokens ?? 0);
        var answeredModel = string.IsNullOrWhiteSpace(message.Model.Raw()) ? modelId : message.Model.Raw();
        var cost = ApiModels.PriceOf(answeredModel).Cost(tokens);
        var answer = string.Concat(message.Content.Select(block => block.Value).OfType<TextBlock>().Select(block => block.Text));
        var report = Report(started, answeredModel, tokens, cost, stopwatch, trace(answer));
        logger.LogDebug("Anthropic API call for item {ItemId}: {Model}, {Input} in + {CacheRead} cache read + {CacheWrite} cache write, {Output} out, ${Cost:0.0000}",
            request.MediaItemId, answeredModel, tokens.InputTokens, tokens.CacheReadTokens, tokens.CacheWriteTokens, tokens.OutputTokens, cost);

        var stop = message.StopReason?.Raw();
        if (string.Equals(stop, "refusal", StringComparison.Ordinal))
        {
            return VisionAssessmentOutcome.Fail(AiFailureKind.InvalidOutput, "The model declined to judge these frames.", report);
        }

        if (string.Equals(stop, "max_tokens", StringComparison.Ordinal))
        {
            return VisionAssessmentOutcome.Fail(AiFailureKind.InvalidOutput, "The answer was cut off at the output limit.", report);
        }

        var verdict = StructuredVerdictParser.Parse(answer, answeredModel, PromptVersion);
        if (verdict is null)
        {
            logger.LogWarning("Unparsable structured output for item {ItemId}: {Output}", request.MediaItemId, answer);
            return VisionAssessmentOutcome.Fail(AiFailureKind.InvalidOutput, "The answer did not contain a valid verdict.", report);
        }

        return VisionAssessmentOutcome.Success(verdict, report);
    }

    /// <summary>Tells a failure of the API apart (the SDK's typed exceptions), or <see langword="null"/> for a bug.</summary>
    /// <param name="exception">The exception.</param>
    /// <returns>The failure kind and its message.</returns>
    internal static (AiFailureKind Kind, string Message)? Classify(Exception exception) => exception switch
    {
        AnthropicUnauthorizedException => (AiFailureKind.ProviderUnavailable, "The Anthropic API refused the key (401) — check it in Settings → Claude & quota."),
        AnthropicForbiddenException ex => (AiFailureKind.ProviderUnavailable, $"The Anthropic API refused the call (403): {Short(ex.Message)}"),
        AnthropicRateLimitException ex => (AiFailureKind.ProviderError, $"The Anthropic API is busy for this key (429): {Short(ex.Message)}"),
        // The SDK's timeout (after its own retries): a TaskCanceledException wrapping a TimeoutException — not the user's cancel.
        TaskCanceledException { InnerException: TimeoutException } => (AiFailureKind.Timeout, "The Anthropic API did not answer in time."),
        AnthropicIOException ex => (AiFailureKind.ProviderError, $"The Anthropic API could not be reached: {Short(ex.Message)}"),
        AnthropicApiException ex => (AiFailureKind.ProviderError, $"The Anthropic API failed: {Short(ex.Message)}"),
        TimeoutException => (AiFailureKind.Timeout, "The Anthropic API did not answer in time."),
        HttpRequestException ex => (AiFailureKind.ProviderError, $"The Anthropic API could not be reached: {Short(ex.Message)}"),
        _ => null,
    };

    private static string Short(string message) => message.Length <= 300 ? message : message[..300] + "…";

    private static AiCallReport Report(DateTime started, string model, TokenUsage tokens, double cost, Stopwatch stopwatch, AiCallTrace trace) =>
        new(started, model, tokens, ContextWindow, cost, stopwatch.ElapsedMilliseconds, 1, null, trace, ServiceId.AnthropicApi);
}
