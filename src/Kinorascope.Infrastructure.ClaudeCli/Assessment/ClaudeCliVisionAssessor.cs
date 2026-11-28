using Microsoft.Extensions.Logging;
using Kinorascope.Application.Abstractions;
using Kinorascope.Application.Analysis;
using Kinorascope.Application.Settings;
using Kinorascope.Domain.Usage;
using Kinorascope.Infrastructure.ClaudeCli.Execution;
using Kinorascope.Infrastructure.ClaudeCli.Prompts;
using Kinorascope.Infrastructure.Imaging;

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
                ? CreateCall(request, claude, prompt: VisionMessageBuilder.BuildText(request, includePaths: true), stdin: null, tools: "Read",
                    directories: [dataFolder.FramesRoot])
                : CreateCall(request, claude, prompt: null, stdin: VisionMessageBuilder.BuildStreamJsonMessage(request, File.ReadAllBytes), tools: string.Empty,
                    directories: []);
            imageTraces = DescribeImages(request.Images);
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
            VisionMessageBuilder.BuildText(request, includePaths: transport == ImageTransport.FilePathReadTool),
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

    /// <summary>Describes the images as sent: kind, index, position, pixel size and bytes.</summary>
    /// <param name="images">The images of the request.</param>
    /// <returns>The image traces.</returns>
    internal static IReadOnlyList<AiImageTrace> DescribeImages(IReadOnlyList<VisionImage> images) =>
        images.Select(image =>
            {
                // The trace is informational: an unreadable header must never block the AI call itself.
                (int Width, int Height)? size;
                try
                {
                    size = JpegDimensions.Read(image.AbsolutePath);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    size = null;
                }

                var file = new FileInfo(image.AbsolutePath);
                return new AiImageTrace(image.Kind, image.Index, image.Timestamp.TotalSeconds, size?.Width, size?.Height, file.Exists ? file.Length : 0);
            })
            .ToList();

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
