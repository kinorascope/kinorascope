using System.Text.Json;
using Microsoft.Extensions.Logging;
using Kinorascope.Application.Abstractions;
using Kinorascope.Application.Catalog;
using Kinorascope.Application.Settings;
using Kinorascope.Domain.Common;
using Kinorascope.Infrastructure.Processes;

namespace Kinorascope.Infrastructure.Media.Probing;

/// <summary>
/// Reads everything a file says about itself for the film page's <em>Technical</em> tab: FFprobe's format, streams and chapters, the first
/// video frame's side data (HDR metadata) and the first megabyte (the encoder's settings). Reads only; nothing is stored.
/// </summary>
public sealed class FfprobeFileInspector(
    FfmpegToolLocator locator,
    ExternalProcessRunner runner,
    ISettingsStore settings,
    IDataFolder dataFolder,
    ILogger<FfprobeFileInspector> logger) : IMediaFileInspector
{
    /// <inheritdoc />
    public async Task<Result<FileInspection>> InspectAsync(string path, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var ffprobe = locator.FindFfprobe();
        if (ffprobe is null)
        {
            return Result.Failure<FileInspection>(new Error(ProbeErrors.ToolMissing, ProbeErrors.ToolMissingMessage));
        }

        if (!File.Exists(path))
        {
            return Result.Failure<FileInspection>(new Error("Media.FileMissing", $"{path} was not found."));
        }

        var timeout = TimeSpan.FromSeconds(Math.Max(10, settings.Current.MediaTools.ProbeTimeoutSeconds));
        var report = await runner.RunAsync(
            new ProcessRequest(ffprobe, ["-v", "error", "-print_format", "json", "-show_format", "-show_streams", "-show_chapters", path], dataFolder.TempRoot, timeout),
            null,
            cancellationToken).ConfigureAwait(false);
        if (report.TimedOut || !report.StandardOutput.TrimStart().StartsWith('{'))
        {
            var reason = report.TimedOut ? "timed out" : report.StandardError.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? $"exit code {report.ExitCode}";
            return Result.Failure<FileInspection>(new Error("Media.InspectFailed", $"ffprobe could not read {path}: {reason}"));
        }

        var frame = await runner.RunAsync(
            new ProcessRequest(ffprobe,
                ["-v", "error", "-select_streams", "v:0", "-read_intervals", "%+#1", "-show_frames", "-show_entries", "frame=side_data_list", "-print_format", "json", path],
                dataFolder.TempRoot, timeout),
            null,
            cancellationToken).ConfigureAwait(false);

        var head = new byte[EncoderSignature.SearchBytes];
        int read;
        await using (var stream = File.OpenRead(path))
        {
            read = await stream.ReadAtLeastAsync(head, head.Length, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false);
        }

        try
        {
            var inspection = FileInspectionParser.Parse(path, report.StandardOutput, frame.Succeeded ? frame.StandardOutput : null, head.AsSpan(0, read));
            logger.LogDebug("Inspected {Path}: {Sections} sections", path, inspection.Sections.Count);
            return Result.Success(inspection);
        }
        catch (JsonException ex)
        {
            return Result.Failure<FileInspection>(new Error("Media.InspectUnreadable", $"ffprobe's report of {path} could not be read: {ex.Message}"));
        }
    }
}
