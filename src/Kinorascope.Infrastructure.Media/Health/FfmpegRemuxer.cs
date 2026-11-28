using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Kinorascope.Application.Abstractions;
using Kinorascope.Application.Health;
using Kinorascope.Domain.Common;
using Kinorascope.Infrastructure.FileSystem;
using Kinorascope.Infrastructure.Processes;

namespace Kinorascope.Infrastructure.Media.Health;

/// <summary>
/// Remuxes a file into Matroska without re-encoding: FFmpeg stream copy of the video, every
/// audio and subtitle track, new timestamps (<c>+genpts</c> — an AVI without an index), <c>mpeg4_unpack_bframes</c> for MPEG-4 ASP
/// (Matroska has no packed B-frames). FFmpeg's MKV seeks at once; mkvmerge's did not for an AVI whose index was never written. The output goes to
/// a <c>.partial.mkv</c> first and is renamed when FFmpeg succeeded; the source is only read.
/// </summary>
/// <param name="locator">FFmpeg / FFprobe.</param>
/// <param name="runner">Process runner (the codec probe).</param>
/// <param name="fileSystem">Guarded writer (the output).</param>
/// <param name="dataFolder">Data folder (working directory).</param>
/// <param name="logger">Logger.</param>
public sealed class FfmpegRemuxer(FfmpegToolLocator locator, ExternalProcessRunner runner, GuardedFileSystem fileSystem, IDataFolder dataFolder, ILogger<FfmpegRemuxer> logger)
    : IRemuxer
{
    /// <inheritdoc />
    public async Task<Result<RemuxResult>> RemuxAsync(string sourcePath, string outputPath, CancellationToken cancellationToken)
    {
        var ffmpeg = locator.FindFfmpeg();
        var ffprobe = locator.FindFfprobe();
        if (ffmpeg is null || ffprobe is null)
        {
            return Result.Failure<RemuxResult>(new Error("Remux.NoFfmpeg", "ffmpeg.exe / ffprobe.exe were not found (PATH or Settings → Media tools)."));
        }

        var probe = await runner.RunAsync(new ProcessRequest(ffprobe, ["-v", "error", "-select_streams", "v:0", "-show_entries", "stream=codec_name", "-of", "csv=p=0", sourcePath],
            dataFolder.TempRoot, TimeSpan.FromSeconds(60)), null, cancellationToken).ConfigureAwait(false);
        var codec = probe.StandardOutput.Trim().ToLowerInvariant();
        var partial = Path.ChangeExtension(outputPath, ".partial.mkv");
        fileSystem.PrepareExternalOutput(partial);
        fileSystem.DeleteFileIfExists(partial);

        List<string> args = ["-hide_banner", "-nostdin", "-y", "-v", "error", "-fflags", "+genpts", "-i", sourcePath, "-map", "0:v", "-map", "0:a?", "-map", "0:s?", "-c", "copy"];
        if (codec == "mpeg4")
        {
            args.AddRange(["-bsf:v", "mpeg4_unpack_bframes"]);
        }

        args.Add(partial);
        var stopwatch = Stopwatch.StartNew();
        var errors = new List<string>();
        int exitCode;
        using (var process = LongRunningProcess.Start(new LongProcessRequest(ffmpeg, args, dataFolder.TempRoot), null, logger, line =>
        {
            lock (errors)
            {
                if (!string.IsNullOrWhiteSpace(line) && errors.Count < 5)
                {
                    errors.Add(line);
                }
            }
        }))
        {
            try
            {
                exitCode = await process.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                fileSystem.DeleteFileIfExists(partial);
                throw;
            }
        }

        if (exitCode != 0 || !File.Exists(partial))
        {
            fileSystem.DeleteFileIfExists(partial);
            lock (errors)
            {
                return Result.Failure<RemuxResult>(new Error("Remux.Failed", $"FFmpeg ended with {exitCode}: {string.Join(" | ", errors)}"));
            }
        }

        fileSystem.MoveOwnFile(partial, outputPath);
        return Result.Success(new RemuxResult(outputPath, new FileInfo(outputPath).Length, stopwatch.Elapsed));
    }
}
