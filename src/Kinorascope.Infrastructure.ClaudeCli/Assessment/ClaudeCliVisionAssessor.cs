using Microsoft.Extensions.Logging;
using Kinorascope.Application.Abstractions;
using Kinorascope.Application.Analysis;
using Kinorascope.Application.Settings;
using Kinorascope.Domain.Common;
using Kinorascope.Domain.Usage;
using Kinorascope.Infrastructure.ClaudeCli.Execution;
using Kinorascope.Infrastructure.Vision;
using Kinorascope.Infrastructure.Vision.Prompts;

namespace Kinorascope.Infrastructure.ClaudeCli.Assessment;

/// <summary>
/// Rates an item through <c>claude -p</c> with the subscription: rubric as system prompt, schema v1 as
/// structured output, frames as base64 image blocks (or file paths + <c>Read</c> in the fallback transport).
/// </summary>
/// <param name="runner">CLI runner.</param>
/// <param name="settings">Settings store.</param>
/// <param name="dataFolder">Data folder (frame root for the file-path transport).</param>
/// <param name="logger">Logger.</param>
public sealed class ClaudeCliVisionAssessor(
    ClaudeCliRunner runner,
    ISettingsStore settings,
    IDataFolder dataFolder,
    ILogger<ClaudeCliVisionAssessor> logger) : IVisionQualityAssessor
{
    /// <inheritdoc />
    public ServiceId Service => ServiceId.ClaudeCode;

    /// <inheritdoc />
    /// <remarks>Claude Code's readiness shows only when it is called (the runner refuses without the consent).</remarks>
    public bool IsConfigured => true;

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
        var transport = Enum.TryParse<ImageTransport>(claude.ImageTransport, ignoreCase: true, out var parsed) ? parsed : ImageTransport.Base64StreamJson;
        ClaudeCliCall call;
        IReadOnlyList<AiImageTrace> imageTraces;
        try
        {
            call = transport == ImageTransport.FilePathReadTool
                ? CreateCall(request, claude, prompt: VisionText.Build(request, includePaths: true), stdin: null, tools: "Read",
                    directories: [dataFolder.FramesRoot])
                : CreateCall(request, claude, prompt: null, stdin: VisionMessageBuilder.BuildStreamJsonMessage(request, File.ReadAllBytes), tools: string.Empty,
                    directories: []);
            imageTraces = ImageTraces.Describe(request.Images);
        }
        catch (IOException ex)
        {
            logger.LogWarning(ex, "Frames of item {ItemId} cannot be read", request.MediaItemId);
            return VisionAssessmentOutcome.Fail(AiFailureKind.InvalidOutput, $"Frames cannot be read: {ex.Message}");
        }

        ClaudeCliRunResult run;
        try
        {
            run = await runner.RunAsync(call, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return VisionAssessmentOutcome.Fail(AiFailureKind.Cancelled, "The assessment was cancelled.");
        }

        var trace = AiCallTrace.Create(
            request.ModelAlias,
            request.Effort,
            transport.ToString(),
            request.Metadata.Title is not null,
            request.AnalysisId?.Value,
            VisionText.Build(request, includePaths: transport == ImageTransport.FilePathReadTool),
            imageTraces,
            run.Transcript.Result?.StructuredOutput ?? run.Transcript.Result?.ResultText ?? run.ErrorMessage);
        var report = run.ToReport() is { } callReport ? callReport with { Trace = trace } : null;
        if (!run.IsSuccess)
        {
            return VisionAssessmentOutcome.Fail(run.Failure!.Value, run.ErrorMessage ?? "Unknown error.", report, run.RetryAfterUtc);
        }

        var result = run.Transcript.Result!;
        var modelId = report?.Model ?? request.ModelAlias;
        var verdict = StructuredVerdictParser.Parse(result.StructuredOutput ?? result.ResultText, modelId, PromptVersion);
        if (verdict is null)
        {
            logger.LogWarning("Unparsable structured output for item {ItemId}: {Output}", request.MediaItemId, result.StructuredOutput ?? result.ResultText);
            return VisionAssessmentOutcome.Fail(AiFailureKind.InvalidOutput, "The answer did not contain a valid verdict.", report);
        }

        return VisionAssessmentOutcome.Success(verdict, report!);
    }

    private static ClaudeCliCall CreateCall(
        VisionAssessmentRequest request, ClaudeSettings claude, string? prompt, string? stdin, string tools, IReadOnlyList<string> directories) =>
        new(
            request.ModelAlias,
            request.Effort,
            PromptLibrary.CurrentRubric,
            PromptLibrary.CurrentSchema,
            prompt,
            stdin,
            tools,
            directories,
            TimeSpan.FromSeconds(Math.Max(30, claude.TimeoutSeconds)),
            QuotaSnapshotSource.RateLimitEvent);
}
