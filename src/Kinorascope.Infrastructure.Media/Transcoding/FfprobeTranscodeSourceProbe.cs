using System.Text.Json;
using Microsoft.Extensions.Logging;
using Kinorascope.Application.Abstractions;
using Kinorascope.Application.Settings;
using Kinorascope.Application.Transcoding;
using Kinorascope.Domain.Common;
using Kinorascope.Domain.Transcoding;
using Kinorascope.Infrastructure.Processes;

namespace Kinorascope.Infrastructure.Media.Transcoding;

/// <summary>Probes a re-encoding source with FFprobe (read only — Rule #1).</summary>
/// <param name="locator">Tool locator.</param>
/// <param name="runner">Process runner.</param>
/// <param name="settings">Settings.</param>
/// <param name="dataFolder">Data folder (working directory).</param>
/// <param name="logger">Logger.</param>
public sealed class FfprobeTranscodeSourceProbe(
    FfmpegToolLocator locator,
    ExternalProcessRunner runner,
    ISettingsStore settings,
    IDataFolder dataFolder,
    ILogger<FfprobeTranscodeSourceProbe> logger) : ITranscodeSourceProbe
{
    /// <inheritdoc />
    public async Task<Result<TranscodeSource>> ProbeAsync(string path, CancellationToken cancellationToken)
    {
        if (locator.FindFfprobe() is not { } ffprobe)
        {
            return Result.Failure<TranscodeSource>(new Error("Media.FfprobeMissing", "ffprobe.exe was not found (PATH or Settings → Media tools)."));
        }

        var file = new FileInfo(path);
        if (!file.Exists)
        {
            return Result.Failure<TranscodeSource>(new Error("Transcode.SourceMissing", $"The source file does not exist: {path}"));
        }

        var timeout = TimeSpan.FromSeconds(Math.Max(10, settings.Current.MediaTools.ProbeTimeoutSeconds));
        var main = await runner.RunAsync(
            new ProcessRequest(ffprobe, ["-v", "error", "-print_format", "json", "-show_format", "-show_streams", "-show_chapters", path], dataFolder.TempRoot, timeout),
            null,
            cancellationToken).ConfigureAwait(false);
        if (main.TimedOut || !main.StandardOutput.Contains("\"streams\"", StringComparison.Ordinal))
        {
            var reason = main.TimedOut ? "timed out" : main.StandardError.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? $"exit code {main.ExitCode}";
            return Result.Failure<TranscodeSource>(new Error("Transcode.ProbeFailed", $"ffprobe failed: {reason}"));
        }

        var frame = await runner.RunAsync(
            new ProcessRequest(
                ffprobe,
                ["-v", "error", "-select_streams", "v:0", "-read_intervals", "%+#1", "-show_frames", "-show_entries", "frame=side_data_list", "-print_format", "json", path],
                dataFolder.TempRoot,
                timeout),
            null,
            cancellationToken).ConfigureAwait(false);

        try
        {
            var source = TranscodeSourceParser.Parse(path, file.Length, main.StandardOutput, frame.Succeeded ? frame.StandardOutput : null);
            if (source.GoPro is { } recording)
            {
                source = source with { GoPro = ReadGoPro(path, recording) };
            }

            logger.LogDebug(
                "Probed encode source {Path}: {Format}, {Audio} audio / {Subtitles} subtitle tracks, {Chapters} chapters, {Attachments} attachments",
                path, source.Video.FormatLabel, source.Audio.Count(), source.Subtitles.Count(), source.ChapterCount, source.AttachmentCount);
            return Result.Success(source);
        }
        catch (Exception ex) when (ex is JsonException or FormatException)
        {
            return Result.Failure<TranscodeSource>(new Error("Transcode.ProbeUnreadable", $"ffprobe output could not be read: {ex.Message}"));
        }
    }

    /// <summary>Adds the camera and the GPS time of a GoPro clip; a file that cannot be read keeps what FFprobe found.</summary>
    private GoProRecording ReadGoPro(string path, GoProRecording recording)
    {
        try
        {
            var read = GoProMetadataReader.Read(path, recording);
            logger.LogDebug("GoPro clip {Path}: {Camera}, camera clock {CameraTime}, GPS {Gps}, time zone {Zone} min", path, read.Camera?.Model ?? "camera unknown",
                read.CameraTimeUtc?.ToString("u", System.Globalization.CultureInfo.InvariantCulture) ?? "-",
                read.GpsTimeUtc?.ToString("u", System.Globalization.CultureInfo.InvariantCulture) ?? "-", read.TimeZoneMinutes);
            return read;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentOutOfRangeException or EndOfStreamException)
        {
            logger.LogWarning(ex, "The GoPro metadata of {Path} could not be read — the clip is encoded without the camera's settings", path);
            return recording;
        }
    }
}
