using System.Text.Json;
using Microsoft.Extensions.Logging;
using Kinorascope.Application.Abstractions;
using Kinorascope.Application.Catalog;
using Kinorascope.Application.Settings;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Common;
using Kinorascope.Infrastructure.Processes;

namespace Kinorascope.Infrastructure.Media.Probing;

/// <summary>FFprobe adapter. Read-only: FFprobe only reads the media file.</summary>
public sealed class FfprobeMediaProbe(
    FfmpegToolLocator locator,
    ExternalProcessRunner runner,
    ISettingsStore settings,
    IDataFolder dataFolder,
    ILogger<FfprobeMediaProbe> logger) : IMediaProbe
{
    /// <inheritdoc />
    public async Task<Result<TechnicalProfile>> ProbeAsync(string filePath, CancellationToken cancellationToken)
    {
        var ffprobe = locator.FindFfprobe();
        if (ffprobe is null)
        {
            return Result.Failure<TechnicalProfile>(new Error(ProbeErrors.ToolMissing, ProbeErrors.ToolMissingMessage));
        }

        var timeout = TimeSpan.FromSeconds(Math.Max(10, settings.Current.MediaTools.ProbeTimeoutSeconds));
        var main = await runner.RunAsync(
            new ProcessRequest(ffprobe, ["-v", "error", "-print_format", "json", "-show_format", "-show_streams", filePath], dataFolder.TempRoot, timeout),
            null,
            cancellationToken).ConfigureAwait(false);

        // FFprobe may exit with an error because of a broken *audio* header (e.g. vorbis "Extradata missing")
        // while the JSON still describes a perfectly readable video stream — accept that output.
        if (!main.Succeeded && (main.TimedOut || !LooksLikeProbeJson(main.StandardOutput)))
        {
            var fallback = main.TimedOut ? null : await ProbeWithFfmpegAsync(filePath, timeout, cancellationToken).ConfigureAwait(false);
            if (fallback is not null)
            {
                logger.LogDebug("ffprobe failed for {Path}; technical profile read from ffmpeg -i instead", filePath);
                return Result.Success(fallback);
            }

            var reason = main.TimedOut ? "timed out" : FirstLine(main.StandardError) ?? $"exit code {main.ExitCode}";
            return Result.Failure<TechnicalProfile>(new Error("Media.ProbeFailed", $"ffprobe failed: {reason}"));
        }

        if (!main.Succeeded)
        {
            logger.LogDebug("ffprobe reported errors for {Path} but produced usable output: {Error}", filePath, FirstLine(main.StandardError));
        }

        try
        {
            string? firstFrame = null;
            if (FfprobeJsonParser.UsesPqTransfer(main.StandardOutput))
            {
                var frame = await runner.RunAsync(
                    new ProcessRequest(
                        ffprobe,
                        ["-v", "error", "-select_streams", "v:0", "-read_intervals", "%+#1", "-show_frames", "-show_entries", "frame=side_data_list", "-print_format", "json", filePath],
                        dataFolder.TempRoot,
                        timeout),
                    null,
                    cancellationToken).ConfigureAwait(false);
                firstFrame = frame.Succeeded ? frame.StandardOutput : null;
            }

            var profile = FfprobeJsonParser.Parse(main.StandardOutput, firstFrame);
            logger.LogTrace("Probed {Path}: {Codec} {Width}x{Height} {Format}", filePath, profile.Video.Codec, profile.Video.Width, profile.Video.Height, profile.FormatLabel);
            return Result.Success(profile);
        }
        catch (Exception ex) when (ex is JsonException or FormatException)
        {
            return Result.Failure<TechnicalProfile>(new Error("Media.ProbeUnreadable", $"ffprobe output could not be read: {ex.Message}"));
        }
    }

    /// <summary>Fallback: parse the input description printed by <c>ffmpeg -i</c> (still read-only).</summary>
    private async Task<TechnicalProfile?> ProbeWithFfmpegAsync(string filePath, TimeSpan timeout, CancellationToken cancellationToken)
    {
        if (locator.FindFfmpeg() is not { } ffmpeg)
        {
            return null;
        }

        var info = await runner.RunAsync(
            new ProcessRequest(ffmpeg, ["-hide_banner", "-nostdin", "-i", filePath], dataFolder.TempRoot, timeout),
            null,
            cancellationToken).ConfigureAwait(false);
        return FfmpegInfoParser.Parse(info.StandardError);
    }

    private static bool LooksLikeProbeJson(string output) =>
        output.Contains("\"streams\"", StringComparison.Ordinal) && output.Contains("\"codec_type\": \"video\"", StringComparison.Ordinal);

    private static string? FirstLine(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
}
