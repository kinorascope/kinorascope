using Microsoft.Extensions.Logging;
using Kinorascope.Application.Abstractions;
using Kinorascope.Application.Analysis;
using Kinorascope.Application.Settings;
using Kinorascope.Domain.Analysis;
using Kinorascope.Domain.Common;
using Kinorascope.Infrastructure.FileSystem;
using Kinorascope.Infrastructure.Processes;
using Kinorascope.Infrastructure.Imaging;

namespace Kinorascope.Infrastructure.Media.Capture;

/// <summary>
/// FFmpeg frame capture. Reads the media file only; writes images to the frame store
/// and a metrics file to a per-call folder in <c>&lt;DataFolder&gt;\temp</c> (both validated by the guard).
/// </summary>
public sealed class FfmpegFrameCaptureService(
    FfmpegToolLocator locator,
    ExternalProcessRunner runner,
    GuardedFileSystem fileSystem,
    IDataFolder dataFolder,
    ISettingsStore settings,
    ILogger<FfmpegFrameCaptureService> logger) : IFrameCaptureService
{
    /// <inheritdoc />
    public async Task<Result<CapturedFrame>> CaptureAsync(FrameCaptureRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var ffmpeg = locator.FindFfmpeg();
        if (ffmpeg is null)
        {
            return Result.Failure<CapturedFrame>(new Error("Media.FfmpegMissing", "ffmpeg.exe was not found (PATH or Settings → Media tools)."));
        }

        var tonemap = FfmpegCapturePlan.ChooseTonemap(request.Video);
        var (result, missingKeyframe) = await RunAsync(ffmpeg, request, tonemap, FrameSeekMode.Fast, cancellationToken).ConfigureAwait(false);
        if (result.IsFailure && tonemap == TonemapMethod.Libplacebo)
        {
            // No Vulkan device: fall back to zscale and mark the colours as unreliable.
            logger.LogWarning("libplacebo tonemapping failed for {Source}; falling back to zscale: {Error}", request.SourcePath, result.Error!.Message);
            tonemap = TonemapMethod.Unavailable;
            (result, missingKeyframe) = await RunAsync(ffmpeg, request, tonemap, FrameSeekMode.Fast, cancellationToken).ConfigureAwait(false);
        }

        if (missingKeyframe)
        {
            // The file's index marks a non-keyframe as keyframe: the fast seek decoded a P-frame without its reference and
            // produced a grey "residual" picture. Decode from further back instead (file health signal, backlog B5).
            logger.LogWarning("Broken keyframe index in {Source} at {Timestamp}; re-capturing with a hybrid seek", request.SourcePath, request.Timestamp);
            (result, _) = await RunAsync(ffmpeg, request, tonemap, FrameSeekMode.Hybrid, cancellationToken, FfmpegCapturePlan.HybridPreRoll).ConfigureAwait(false);

            // A keyframe interval longer than the pre-roll still yields a residual picture: try once with a longer pre-roll.
            // (Partly damaged pictures that do not look like a residual are not detected — the handler's checks remain.)
            if (result.IsSuccess && result.Value.Metrics.LooksLikeDecodeArtefact())
            {
                logger.LogWarning("Hybrid seek in {Source} at {Timestamp} still decoded an artefact; retrying with a {PreRoll} s pre-roll",
                    request.SourcePath, request.Timestamp, FfmpegCapturePlan.ExtendedHybridPreRoll.TotalSeconds);
                (result, _) = await RunAsync(ffmpeg, request, tonemap, FrameSeekMode.Hybrid, cancellationToken, FfmpegCapturePlan.ExtendedHybridPreRoll)
                    .ConfigureAwait(false);
            }
        }

        return result;
    }

    private async Task<(Result<CapturedFrame> Result, bool MissingKeyframe)> RunAsync(
        string ffmpeg, FrameCaptureRequest request, TonemapMethod tonemap, FrameSeekMode seekMode, CancellationToken cancellationToken,
        TimeSpan? hybridPreRoll = null)
    {
        var displayWidth = FfmpegCapturePlan.DisplayWidth(request.Video);
        var needsAiCopy = request.Kind == FrameKind.Sampled && Math.Max(displayWidth, request.Video.Height) > request.AiMaxImageEdge;

        fileSystem.PrepareExternalOutput(request.Paths.ImageAbsolutePath);
        fileSystem.PrepareExternalOutput(request.Paths.ThumbnailAbsolutePath);
        if (needsAiCopy)
        {
            fileSystem.PrepareExternalOutput(request.Paths.AiImageAbsolutePath);
        }

        var workingDirectory = Path.Combine(dataFolder.TempRoot, Guid.NewGuid().ToString("N"));
        fileSystem.CreateDirectory(workingDirectory);
        try
        {
            var arguments = FfmpegCapturePlan.BuildArguments(
                request.SourcePath,
                request.Timestamp,
                request.Kind,
                request.Video,
                tonemap,
                request.Paths.ImageAbsolutePath,
                needsAiCopy ? request.Paths.AiImageAbsolutePath : null,
                request.Paths.ThumbnailAbsolutePath,
                request.AiMaxImageEdge,
                request.ThumbnailWidth,
                request.NativeCropSize,
                seekMode,
                hybridPreRoll,
                request.CropAt);

            var timeout = TimeSpan.FromSeconds(Math.Max(15, settings.Current.MediaTools.CaptureTimeoutSeconds));
            var process = await runner.RunAsync(new ProcessRequest(ffmpeg, arguments, workingDirectory, timeout), null, cancellationToken).ConfigureAwait(false);
            if (!process.Succeeded || !File.Exists(request.Paths.ImageAbsolutePath))
            {
                var reason = process.TimedOut ? "timed out" : FirstLine(process.StandardError) ?? $"exit code {process.ExitCode}";
                return (Result.Failure<CapturedFrame>(new Error("Media.CaptureFailed", $"ffmpeg failed at {request.Timestamp:hh\\:mm\\:ss}: {reason}")), false);
            }

            var metricsPath = Path.Combine(workingDirectory, FfmpegCapturePlan.MetricsFileName);
            var metrics = File.Exists(metricsPath) ? FfmpegMetricsParser.Parse(await File.ReadAllTextAsync(metricsPath, cancellationToken).ConfigureAwait(false)) : null;
            if (metrics is null)
            {
                return (Result.Failure<CapturedFrame>(new Error("Media.MetricsMissing", "ffmpeg did not produce frame metrics.")), false);
            }

            var dimensions = JpegDimensions.Read(request.Paths.ImageAbsolutePath) ?? (displayWidth, request.Video.Height);
            var missingKeyframe = seekMode == FrameSeekMode.Fast && FfmpegCapturePlan.ReportsMissingKeyframe(process.StandardError);
            return (Result.Success(new CapturedFrame(dimensions.Width, dimensions.Height, metrics, tonemap, needsAiCopy, seekMode)), missingKeyframe);
        }
        finally
        {
            // Best effort: a cleanup error must never hide the real outcome (e.g. the cancellation of a stopped job).
            try
            {
                fileSystem.DeleteDirectoryIfExists(workingDirectory);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(ex, "Temporary capture folder {Folder} could not be deleted", workingDirectory);
            }
        }
    }

    /// <inheritdoc />
    public async Task<Result<DetailMap>> MeasureDetailAsync(string imageAbsolutePath, int width, int height, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(imageAbsolutePath);
        var ffmpeg = locator.FindFfmpeg();
        if (ffmpeg is null)
        {
            return Result.Failure<DetailMap>(new Error("Media.FfmpegMissing", "ffmpeg.exe was not found (PATH or Settings → Media tools)."));
        }

        if (!File.Exists(imageAbsolutePath))
        {
            return Result.Failure<DetailMap>(new Error("Media.FrameMissing", $"The frame {imageAbsolutePath} is not in the frame store."));
        }

        var (columns, rows) = FfmpegCapturePlan.DetailMapSize(width, height);
        var workingDirectory = Path.Combine(dataFolder.TempRoot, Guid.NewGuid().ToString("N"));
        fileSystem.CreateDirectory(workingDirectory);
        try
        {
            var arguments = FfmpegCapturePlan.BuildDetailMapArguments(imageAbsolutePath, columns, rows);
            var timeout = TimeSpan.FromSeconds(Math.Max(15, settings.Current.MediaTools.CaptureTimeoutSeconds));
            var process = await runner.RunAsync(new ProcessRequest(ffmpeg, arguments, workingDirectory, timeout), null, cancellationToken).ConfigureAwait(false);
            var mapPath = Path.Combine(workingDirectory, FfmpegCapturePlan.DetailMapFileName);
            var map = process.Succeeded && File.Exists(mapPath)
                ? FfmpegCapturePlan.ParsePgm(await File.ReadAllBytesAsync(mapPath, cancellationToken).ConfigureAwait(false))
                : null;
            if (map is null || map.Columns != columns || map.Rows != rows)
            {
                var reason = process.TimedOut ? "timed out" : FirstLine(process.StandardError) ?? $"exit code {process.ExitCode}";
                return Result.Failure<DetailMap>(new Error("Media.DetailMapFailed", $"ffmpeg could not measure the detail of {imageAbsolutePath}: {reason}"));
            }

            return Result.Success(map);
        }
        finally
        {
            try
            {
                fileSystem.DeleteDirectoryIfExists(workingDirectory);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(ex, "Temporary capture folder {Folder} could not be deleted", workingDirectory);
            }
        }
    }

    private static string? FirstLine(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
}
