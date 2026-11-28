using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Kinorascope.Application.Settings;
using Kinorascope.Application.Transcoding;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Common;
using Kinorascope.Domain.Transcoding;
using Kinorascope.Infrastructure.FileSystem;
using Kinorascope.Infrastructure.Media.Capture;
using Kinorascope.Infrastructure.Processes;

namespace Kinorascope.Infrastructure.Media.Transcoding;

/// <summary>
/// Test segments and compare frames (ab-av1 method): the range is copy-cut from the source (no
/// re-encode, starts at the keyframe at or before the chosen time), that cut is encoded with the plan's video settings and
/// compared with itself frame by frame (VMAF per frame; HDR frames tonemapped first, labelled approximate). Frames for the compare
/// view are taken by frame number from both files, so they always show the same picture. Everything is written to the entry's
/// segment folder in the data folder; the source is only read.
/// </summary>
/// <param name="locator">FFmpeg locator.</param>
/// <param name="runner">Short process runner.</param>
/// <param name="fileSystem">Guarded file system.</param>
/// <param name="settings">Settings (cores left free).</param>
/// <param name="logger">Logger.</param>
public sealed class FfmpegSegmentEncoder(
    FfmpegToolLocator locator,
    ExternalProcessRunner runner,
    GuardedFileSystem fileSystem,
    ISettingsStore settings,
    ILogger<FfmpegSegmentEncoder> logger) : ISegmentEncoder
{
    /// <summary>Shortest allowed segment.</summary>
    public static readonly TimeSpan MinimumLength = TimeSpan.FromSeconds(5);

    /// <summary>Longest allowed segment (a GoPro clip measured whole instead of the thorough samples — six of 20 s — is up to 120 s).</summary>
    public static readonly TimeSpan MaximumLength = TimeSpan.FromSeconds(120);

    private static readonly TimeSpan StepTimeout = TimeSpan.FromMinutes(10);

    /// <summary>The time limit of a VMAF measurement per second of video measured (≈ 1.3 s with High QoS, ≈ 7 s throttled).</summary>
    private const double VmafSecondsPerSecond = 30;

    /// <summary>
    /// Returns the time limit of a VMAF measurement of the given length (pure; tested): 30 s per second of video, at least ten minutes —
    /// a fixed ten minutes stopped the whole-clip verification of two 4K GoPro clips of 90 and 105 s.
    /// </summary>
    /// <param name="measured">The length of video measured.</param>
    /// <returns>The time limit.</returns>
    internal static TimeSpan VmafTimeout(TimeSpan measured) =>
        TimeSpan.FromSeconds(Math.Max(StepTimeout.TotalSeconds, Math.Max(0, measured.TotalSeconds) * VmafSecondsPerSecond));

    /// <summary>
    /// Changes when the way a sample is cut, encoded or measured changes (the samples measured before are measured again). 2: the key
    /// names the FFmpeg build too.
    /// </summary>
    private const string SampleKeyVersion = "2";

    /// <inheritdoc />
    public async Task<Result<SegmentTry>> EncodeAsync(TranscodePlan plan, SegmentRequest request, int number, IProgress<TranscodeProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(request);
        if (locator.FindFfmpeg() is not { } ffmpeg)
        {
            return Fail<SegmentTry>("Media.FfmpegMissing", "ffmpeg.exe was not found.");
        }

        var start = Window(plan, request).Start;
        progress?.Report(new TranscodeProgress(1, 1, "Cutting the segment", 0, 0, TimeSpan.Zero, 0));
        var cutResult = await CutAsync(ffmpeg, plan, request, cancellationToken).ConfigureAwait(false);
        if (cutResult.IsFailure)
        {
            return Result.Failure<SegmentTry>(cutResult.Error!);
        }

        var reference = cutResult.Value;
        var segmentPlan = SegmentPlan(plan, reference);
        var encoded = Path.Combine(request.WorkFolder, $"try-{number}.mkv");
        fileSystem.PrepareExternalOutput(encoded);
        fileSystem.DeleteFileIfExists(encoded);
        var paths = new TranscodePaths(reference, encoded, segmentPlan.IsTwoPass ? Path.Combine(request.WorkFolder, $"try-{number}-stats.log") : null, null);
        var passes = segmentPlan.IsTwoPass ? 2 : 1;
        var watch = Stopwatch.StartNew();
        long frames = 0;
        var processorTime = TimeSpan.Zero;
        var processorTimeKnown = true;
        for (var pass = 1; pass <= passes; pass++)
        {
            var kind = passes == 1 ? TranscodePass.Single : pass == 1 ? TranscodePass.First : TranscodePass.Second;
            var arguments = FfmpegTranscodeCommandBuilder.Build(segmentPlan, paths, kind);
            var parser = new FfmpegProgressParser();
            var stage = passes == 1 ? "Encoding the segment" : $"Encoding the segment (pass {pass})";
            using var process = LongRunningProcess.Start(new LongProcessRequest(ffmpeg, arguments, request.WorkFolder, ProcessorsToUse()), line =>
            {
                if (parser.Feed(line) is { } block)
                {
                    frames = block.Frame;
                    progress?.Report(new TranscodeProgress(pass, passes, stage, block.Frame, block.Fps, block.OutTime, block.TotalSize));
                }
            }, logger);
            var exit = await process.WaitAsync(cancellationToken).ConfigureAwait(false);
            if (exit != 0)
            {
                var error = string.Join(" | ", process.StandardErrorTail().Where(l => !string.IsNullOrWhiteSpace(l)).TakeLast(2));
                return Fail<SegmentTry>("Transcode.SegmentFailed", $"The segment encode failed (exit code {exit}): {error}");
            }

            if (process.ProcessorTime is { } used)
            {
                processorTime += used;
            }
            else
            {
                processorTimeKnown = false;
            }
        }

        watch.Stop();
        var frameCount = (int)Math.Max(frames, 1);

        // The copy-cut starts at the keyframe at or before the chosen time, so it can be longer than asked: the projection uses the
        // real length of what was encoded.
        var frameRate = plan.Source.Video.FrameRate > 0 ? plan.Source.Video.FrameRate : 24;
        var encodedLength = TimeSpan.FromSeconds(frameCount / frameRate);
        progress?.Report(new TranscodeProgress(1, 1, "Measuring VMAF", 0, 0, TimeSpan.Zero, 0));
        var vmaf = await VmafAsync(ffmpeg, plan, reference, encoded, request.WorkFolder, number, encodedLength, cancellationToken).ConfigureAwait(false);

        // The share of the processors the encode and VMAF kept busy (Analyse & suggest runs as many samples at once as it leaves room for).
        var busySeconds = watch.Elapsed.TotalSeconds + vmaf.Duration.TotalSeconds;
        double? share = processorTimeKnown && vmaf.ProcessorTime is { } vmafTime && busySeconds > 0
            ? Math.Clamp((processorTime + vmafTime).TotalSeconds / busySeconds / (ProcessorsToUse() ?? Environment.ProcessorCount), 0, 1)
            : null;
        var segmentTry = new SegmentTry(number, plan.Settings, start, encodedLength, new FileInfo(reference).Length, new FileInfo(encoded).Length, watch.Elapsed,
            frameCount / Math.Max(0.001, watch.Elapsed.TotalSeconds), frameCount, vmaf.Mean, vmaf.Low, vmaf.Frames, reference, encoded, plan.Hdr.IsHdr)
        {
            ProcessorShare = share,
            FilmVideoBytes = FileSizePolicy.SourceVideoBytes(plan.Source),
            FilmLength = plan.Source.Duration,
        };
        logger.LogInformation("Test segment {Number} of {Source} at {Start}: {Before:0.0} MB → {After:0.0} MB, {Fps:0.0} fps, VMAF {Vmaf}, {Share} of the processor",
            number, plan.Source.Path, start, segmentTry.ReferenceBytes / 1048576.0, segmentTry.EncodedBytes / 1048576.0, segmentTry.Fps,
            vmaf.Mean?.ToString("0.0", CultureInfo.InvariantCulture) ?? "-", share is { } known ? known.ToString("P0", CultureInfo.InvariantCulture) : "?");
        return Result.Success(segmentTry);
    }

    /// <inheritdoc />
    public string SampleKey(TranscodePlan plan, SegmentRequest request)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(request);

        // The same piece of the same file, the same encode command, the same VMAF measurement and the same FFmpeg build (a new build
        // brings other encoder versions — SVT-AV1 4.3 gave 1–3 % bigger files than 4.0.1 at the same CRF): the paths of the work
        // files differ.
        var (start, length) = Window(plan, request);
        var segmentPlan = SegmentPlan(plan, "reference.mkv");
        var paths = new TranscodePaths("reference.mkv", "encoded.mkv", segmentPlan.IsTwoPass ? "stats.log" : null, null);
        var text = new StringBuilder()
            .AppendLine(SampleKeyVersion)
            .AppendLine(BuildIdentity(locator.FindFfmpeg()))
            .AppendLine(plan.Source.Path.ToUpperInvariant())
            .AppendLine(plan.Source.SizeBytes.ToString(CultureInfo.InvariantCulture))
            .AppendLine(plan.Source.VideoIndex.ToString(CultureInfo.InvariantCulture))
            .AppendLine(((long)start.TotalMilliseconds).ToString(CultureInfo.InvariantCulture))
            .AppendLine(((long)length.TotalMilliseconds).ToString(CultureInfo.InvariantCulture))
            .AppendLine(string.Join('\u001f', Vmaf(plan, "T", "L").Arguments));
        var passes = segmentPlan.IsTwoPass ? new[] { TranscodePass.First, TranscodePass.Second } : [TranscodePass.Single];
        foreach (var pass in passes)
        {
            text.AppendLine(string.Join('\u001f', FfmpegTranscodeCommandBuilder.Build(segmentPlan, paths, pass)));
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())))[..32];
    }

    /// <summary>
    /// Returns what identifies an FFmpeg build without starting it: the size and last write time of the executable a link points to
    /// (winget installs a link on <c>PATH</c>). A copy of the same build elsewhere gives the same text; another version or build does not.
    /// </summary>
    /// <param name="ffmpeg">The executable, or <see langword="null"/> when not found.</param>
    /// <returns>The identity text.</returns>
    internal static string BuildIdentity(string? ffmpeg)
    {
        if (ffmpeg is null)
        {
            return "ffmpeg:none";
        }

        try
        {
            var file = new FileInfo(ffmpeg);
            if (file.LinkTarget is not null && file.ResolveLinkTarget(true) is FileInfo target)
            {
                file = target;
            }

            return file.Exists
                ? string.Create(CultureInfo.InvariantCulture, $"ffmpeg:{file.Length}:{file.LastWriteTimeUtc.Ticks}")
                : "ffmpeg:none";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "ffmpeg:unreadable";
        }
    }

    /// <summary>Returns the piece of the source a segment request takes: 5–60 s, moved back so that it ends inside the film.</summary>
    private static (TimeSpan Start, TimeSpan Length) Window(TranscodePlan plan, SegmentRequest request)
    {
        var length = request.Length < MinimumLength ? MinimumLength : request.Length > MaximumLength ? MaximumLength : request.Length;
        var start = request.Start < TimeSpan.Zero ? TimeSpan.Zero : request.Start;
        if (plan.Source.Duration > TimeSpan.Zero && start + length > plan.Source.Duration)
        {
            start = plan.Source.Duration - length < TimeSpan.Zero ? TimeSpan.Zero : plan.Source.Duration - length;
        }

        return (start, length);
    }

    /// <summary>
    /// Returns the plan of a segment: encoded from the cut, video only; dynamic metadata files of the full encode do not exist for a cut; a
    /// segment of an entry whose video is copied measures the encoder's values it keeps.
    /// </summary>
    private static TranscodePlan SegmentPlan(TranscodePlan plan, string reference)
    {
        var hdr = plan.Hdr.Mode is HdrMode.KeepHdr10Plus or HdrMode.ConvertDolbyVisionProfile7 ? plan.Hdr with { Mode = HdrMode.Hdr10 } : plan.Hdr;
        return plan with
        {
            Source = plan.Source with { Path = reference, VideoIndex = 0, Tracks = [], ChapterCount = 0 },
            Hdr = hdr,
            Settings = plan.Settings with { CopyVideo = false },
        };
    }

    /// <inheritdoc />
    public async Task<Result<CompareFrames>> ExtractFramesAsync(SegmentTry segmentTry, int frameIndex, bool withDifference, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(segmentTry);
        if (locator.FindFfmpeg() is not { } ffmpeg)
        {
            return Fail<CompareFrames>("Media.FfmpegMissing", "ffmpeg.exe was not found.");
        }

        var folder = Path.Combine(Path.GetDirectoryName(segmentTry.EncodedPath) ?? string.Empty, $"frames-{segmentTry.Number}");
        fileSystem.CreateDirectory(folder);
        var index = Math.Clamp(frameIndex, 0, Math.Max(0, segmentTry.FrameCount - 1));
        var referenceImage = Path.Combine(folder, $"ref-{index}.png");
        var encodedImage = Path.Combine(folder, $"enc-{index}.png");
        var differenceImage = Path.Combine(folder, $"diff-{index}.png");
        var display = segmentTry.IsHdr ? FfmpegCapturePlan.ZscaleHableChain + "," : string.Empty;
        var select = $"select=eq(n\\,{index.ToString(CultureInfo.InvariantCulture)})";

        var tasks = new List<Task<bool>>();
        if (!File.Exists(referenceImage))
        {
            tasks.Add(ExtractAsync(ffmpeg, segmentTry.ReferencePath, $"{select},{display}format=rgb24", referenceImage, folder, cancellationToken));
        }

        if (!File.Exists(encodedImage))
        {
            tasks.Add(ExtractAsync(ffmpeg, segmentTry.EncodedPath, $"{select},{display}format=rgb24", encodedImage, folder, cancellationToken));
        }

        if (withDifference && !File.Exists(differenceImage))
        {
            fileSystem.PrepareExternalOutput(differenceImage);
            tasks.Add(RunImageAsync(ffmpeg,
            [
                "-hide_banner", "-nostdin", "-y", "-v", "error", "-i", segmentTry.ReferencePath, "-i", segmentTry.EncodedPath,
                "-filter_complex", DifferenceGraph($"[0:v]{select},", $"[1:v]{select},", display, display),
                "-frames:v", "1", "-fps_mode", "passthrough", differenceImage,
            ], differenceImage, folder, cancellationToken));
        }

        var results = await Task.WhenAll(tasks).ConfigureAwait(false);
        if (results.Any(ok => !ok) || !File.Exists(referenceImage) || !File.Exists(encodedImage))
        {
            return Fail<CompareFrames>("Transcode.FrameFailed", $"Frame {index} could not be extracted.");
        }

        return Result.Success(new CompareFrames(referenceImage, encodedImage, withDifference && File.Exists(differenceImage) ? differenceImage : null));
    }

    /// <inheritdoc />
    public async Task<Result<CompareFrames>> ExtractFilmFramesAsync(FilmCompare film, long frameIndex, bool withDifference, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(film);
        if (locator.FindFfmpeg() is not { } ffmpeg)
        {
            return Fail<CompareFrames>("Media.FfmpegMissing", "ffmpeg.exe was not found.");
        }

        // Only the current frame is kept: a 1080p frame is a few MB and the user scrubs through a whole film.
        fileSystem.CreateDirectory(film.WorkFolder);
        RemoveOlderFrames(film.WorkFolder);
        var index = Math.Clamp(frameIndex, 0, Math.Max(0, film.FrameCount - 1));
        var name = index.ToString(CultureInfo.InvariantCulture);
        var referenceImage = Path.Combine(film.WorkFolder, $"ref-{name}.png");
        var encodedImage = Path.Combine(film.WorkFolder, $"enc-{name}.png");
        var differenceImage = Path.Combine(film.WorkFolder, $"diff-{name}.png");
        var referenceSeek = FilmSeekArguments(film.ReferenceTiming, index, film.FrameRate);
        var encodedSeek = FilmSeekArguments(film.EncodedTiming, index, film.FrameRate);
        var referenceDisplay = film.ReferenceIsHdr ? FfmpegCapturePlan.ZscaleHableChain + "," : string.Empty;
        var encodedDisplay = film.EncodedIsHdr ? FfmpegCapturePlan.ZscaleHableChain + "," : string.Empty;

        var tasks = new List<Task<bool>>
        {
            ExtractFilmFrameAsync(ffmpeg, referenceSeek, film.ReferencePath, referenceDisplay, referenceImage, film.WorkFolder, cancellationToken),
            ExtractFilmFrameAsync(ffmpeg, encodedSeek, film.EncodedPath, encodedDisplay, encodedImage, film.WorkFolder, cancellationToken),
        };
        if (withDifference)
        {
            fileSystem.PrepareExternalOutput(differenceImage);
            tasks.Add(RunImageAsync(ffmpeg,
            [
                "-hide_banner", "-nostdin", "-y", "-v", "error", .. referenceSeek, "-i", film.ReferencePath, .. encodedSeek, "-i", film.EncodedPath,
                "-filter_complex", DifferenceGraph("[0:v:0]", "[1:v:0]", referenceDisplay, encodedDisplay),
                "-frames:v", "1", "-fps_mode", "passthrough", differenceImage,
            ], differenceImage, film.WorkFolder, cancellationToken));
        }

        var results = await Task.WhenAll(tasks).ConfigureAwait(false);
        if (results.Any(ok => !ok) || !File.Exists(referenceImage) || !File.Exists(encodedImage))
        {
            return Fail<CompareFrames>("Transcode.FrameFailed", $"Frame {index:N0} could not be extracted.");
        }

        return Result.Success(new CompareFrames(referenceImage, encodedImage, withDifference && File.Exists(differenceImage) ? differenceImage : null));
    }

    /// <summary>
    /// Returns the filter graph of the difference image (×4 luma): the two pictures paired by their number on one time base. <c>blend</c>
    /// pairs its inputs by time and passes the original through unchanged while the encode has no frame yet — after the seek a GoPro
    /// MP4's frame sat at 16.68 ms (1001/30000) and the Matroska encode's at 17 ms (rounded to ms), so the "difference" was the original
    /// itself, four times brighter (measured on a GoPro clip: mean 94 instead of 2.4).
    /// </summary>
    /// <param name="reference">The original's input label with what comes first (a frame selection ends with a comma).</param>
    /// <param name="encoded">The encode's input label with what comes first.</param>
    /// <param name="referenceDisplay">The original's tonemapping chain ending with a comma, or empty.</param>
    /// <param name="encodedDisplay">The encode's tonemapping chain ending with a comma, or empty.</param>
    /// <returns>The graph.</returns>
    internal static string DifferenceGraph(string reference, string encoded, string referenceDisplay, string encodedDisplay)
    {
        const string byNumber = "settb=AVTB,setpts=N,";
        return $"{reference}{byNumber}{referenceDisplay}format=yuv444p[a];{encoded}{byNumber}{encodedDisplay}format=yuv444p[b];" +
               "[a][b]blend=all_mode=difference,lutyuv=y=val*4:u=128:v=128,format=rgb24";
    }

    /// <summary>
    /// Returns the input seek of a frame of a whole film: each file by its own timing (half a frame before the frame, after the video's
    /// offset in the file — the same rule as the encode parts), so the original and the encode show the same picture; without a
    /// known timing the frame rate is used. The first frame needs no seek.
    /// </summary>
    /// <param name="timing">The file's video timing, when known.</param>
    /// <param name="frame">0-based frame number.</param>
    /// <param name="frameRate">Frame rate used without a timing.</param>
    /// <returns>The <c>-ss</c> arguments (empty for the first frame).</returns>
    internal static IReadOnlyList<string> FilmSeekArguments(VideoTiming? timing, long frame, double frameRate)
    {
        var seconds = timing is { RateNumerator: > 0, RateDenominator: > 0 }
            ? timing.SeekSecondsOf(frame)
            : frame > 0 ? (frame - 0.5) / (frameRate > 0 ? frameRate : 24) : null;
        return seconds is { } value ? ["-ss", value.ToString("0.######", CultureInfo.InvariantCulture)] : [];
    }

    /// <summary>Reads the pooled mean, the 1 % low and the per-frame scores of a libvmaf JSON log.</summary>
    /// <param name="json">The log content.</param>
    /// <returns>Mean, 1 % low and per-frame values (empty when unreadable).</returns>
    internal static (double? Mean, double? Low, IReadOnlyList<double> Frames) ParseVmafLog(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var frames = document.RootElement.GetProperty("frames").EnumerateArray()
                .Select(frame => frame.GetProperty("metrics").GetProperty("vmaf").GetDouble())
                .ToList();
            if (frames.Count == 0)
            {
                return (null, null, []);
            }

            // 1 % low = the average of the worst 1 % of the frames (at least one frame).
            var low = frames.OrderBy(value => value).Take(Math.Max(1, frames.Count / 100)).Average();
            var mean = document.RootElement.TryGetProperty("pooled_metrics", out var pooled)
                ? pooled.GetProperty("vmaf").GetProperty("mean").GetDouble()
                : frames.Average();
            return (mean, low, frames);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return (null, null, []);
        }
    }

    private async Task<(double? Mean, double? Low, IReadOnlyList<double> Frames, TimeSpan Duration, TimeSpan? ProcessorTime)> VmafAsync(
        string ffmpeg,
        TranscodePlan plan,
        string reference,
        string encoded,
        string folder,
        int number,
        TimeSpan length,
        CancellationToken cancellationToken)
    {
        var threads = Math.Max(1, Environment.ProcessorCount - 2).ToString(CultureInfo.InvariantCulture);
        var measure = Vmaf(plan, threads, $"try-{number}-vmaf.json");
        foreach (var log in measure.Logs)
        {
            fileSystem.PrepareExternalOutput(Path.Combine(folder, log));
        }

        // Frames are paired by number, not by timestamp: the encode shifts the timestamps of a few frames (B-frames, Matroska
        // rounding) and libvmaf's frame sync then compared different pictures (measured: frame VMAF 0, mean 84 → 91 by number).
        // High QoS like the encode: throttled while the app is in the background, VMAF ran five times slower.
        var paths = measure.Logs.Select(log => Path.Combine(folder, log)).ToList();
        Task<ProcessResult> MeasureAsync(string level) => LongRunningProcess.RunAsync(
            new LongProcessRequest(ffmpeg, ["-hide_banner", "-nostdin", "-v", level, "-i", encoded, "-i", reference, .. measure.Arguments], folder),
            VmafTimeout(length),
            logger,
            cancellationToken);
        bool Measured(ProcessResult run) => run.Succeeded && paths.All(File.Exists);

        var result = await MeasureAsync("error").ConfigureAwait(false);
        var spent = result.Duration;
        var processorTime = result.ProcessorTime;
        if (!Measured(result))
        {
            // An analysis sample once failed with exit code 1 and not a word on stderr at level error: what FFmpeg said last and what the
            // VMAF logs hold go into the log, and the sample is measured once more with FFmpeg's warnings — a passing hiccup gives its VMAF
            // back, a real fault says why (a run stopped by its time limit would only take as long again).
            logger.LogWarning("VMAF of test segment {Number} failed (exit code {ExitCode}, stopped by the time limit: {TimedOut}; {Logs}): {Error}",
                number, result.ExitCode, result.TimedOut, DescribeLogs(paths), LastLines(result.StandardError));
            if (result.TimedOut)
            {
                return (null, null, [], spent, processorTime);
            }

            var again = await MeasureAsync("warning").ConfigureAwait(false);
            spent += again.Duration;
            processorTime = processorTime is { } first && again.ProcessorTime is { } second ? first + second : null;
            if (!Measured(again))
            {
                logger.LogWarning("VMAF of test segment {Number} failed again (exit code {ExitCode}, stopped by the time limit: {TimedOut}; {Logs}): {Error} — command: ffmpeg {Arguments}",
                    number, again.ExitCode, again.TimedOut, DescribeLogs(paths), LastLines(again.StandardError),
                    string.Join(' ', measure.Arguments));
                return (null, null, [], spent, processorTime);
            }

            logger.LogInformation("VMAF of test segment {Number} measured on the second try{Said}", number,
                again.StandardError.Trim().Length > 0 ? $" — FFmpeg said: {LastLines(again.StandardError)}" : string.Empty);
        }

        var measured = new List<(double? Mean, double? Low, IReadOnlyList<double> Frames)>();
        foreach (var path in paths)
        {
            measured.Add(ParseVmafLog(await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false)));
        }

        var (mean, low, frames) = Weaker(measured);
        return (mean, low, frames, spent, processorTime);
    }

    /// <inheritdoc />
    public async Task<Result<long>> ReferenceBytesAsync(TranscodePlan plan, SegmentRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(request);
        if (locator.FindFfmpeg() is not { } ffmpeg)
        {
            return Fail<long>("Media.FfmpegMissing", "ffmpeg.exe was not found.");
        }

        var cut = await CutAsync(ffmpeg, plan, request, cancellationToken).ConfigureAwait(false);
        return cut.IsFailure ? Result.Failure<long>(cut.Error!) : Result.Success(new FileInfo(cut.Value).Length);
    }

    /// <summary>
    /// Returns the copy-cut of the original's video for a segment, cut when it is not there yet (under another name and renamed when
    /// complete: a stopped analysis never leaves half a cut to be used again).
    /// </summary>
    private async Task<Result<string>> CutAsync(string ffmpeg, TranscodePlan plan, SegmentRequest request, CancellationToken cancellationToken)
    {
        var (start, length) = Window(plan, request);
        fileSystem.CreateDirectory(request.WorkFolder);
        var reference = Path.Combine(request.WorkFolder, $"ref-{(long)start.TotalMilliseconds}-{(long)length.TotalMilliseconds}.mkv");
        if (File.Exists(reference))
        {
            return Result.Success(reference);
        }

        var cutting = Path.Combine(request.WorkFolder, $"ref-{(long)start.TotalMilliseconds}-{(long)length.TotalMilliseconds}.cutting.mkv");
        fileSystem.PrepareExternalOutput(cutting);
        fileSystem.DeleteFileIfExists(cutting);
        var cut = await runner.RunAsync(new ProcessRequest(ffmpeg, CutArguments(plan.Source, start, length, cutting), request.WorkFolder, StepTimeout), null, cancellationToken)
            .ConfigureAwait(false);
        if (!cut.Succeeded || !File.Exists(cutting))
        {
            fileSystem.DeleteFileIfExists(cutting);
            return Fail<string>("Transcode.SegmentCutFailed", $"The segment could not be cut: {FirstLine(cut.StandardError)}");
        }

        fileSystem.MoveOwnFile(cutting, reference);
        return Result.Success(reference);
    }

    /// <summary>
    /// Returns the copy-cut's FFmpeg arguments (pure; tested): the source's video from the key frame at or before the start, without metadata or
    /// chapters. A packet without a time gets one (<c>+genpts</c>) and MPEG-4 ASP has its B-frames unpacked (<c>mpeg4_unpack_bframes</c>) — Matroska
    /// refused an XviD AVI's packets ("Can't write packet with unknown timestamp"), as the health check's remux does it.
    /// </summary>
    /// <param name="source">The source.</param>
    /// <param name="start">Where the segment starts.</param>
    /// <param name="length">Its length.</param>
    /// <param name="output">The cut's file.</param>
    /// <returns>The arguments.</returns>
    internal static IReadOnlyList<string> CutArguments(TranscodeSource source, TimeSpan start, TimeSpan length, string output)
    {
        List<string> arguments =
        [
            "-hide_banner", "-nostdin", "-y", "-v", "error", "-fflags", "+genpts", "-ss", Seconds(start), "-i", source.Path, "-t", Seconds(length),
            "-map", $"0:{source.VideoIndex}", "-c", "copy",
        ];
        if (string.Equals(source.Video.Codec, "mpeg4", StringComparison.OrdinalIgnoreCase))
        {
            arguments.AddRange(["-bsf:v", "mpeg4_unpack_bframes"]);
        }

        arguments.AddRange(["-map_metadata", "-1", "-map_chapters", "-1", output]);
        return arguments;
    }

    /// <summary>Returns the last lines a tool wrote to stderr in one line (<c>a | b | c</c>), or <c>no error output</c>.</summary>
    /// <param name="text">The stderr text.</param>
    /// <param name="count">How many lines at most.</param>
    /// <returns>The text.</returns>
    internal static string LastLines(string text, int count = 8)
    {
        var lines = (text ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return lines.Length == 0 ? "no error output" : string.Join(" | ", lines.TakeLast(count));
    }

    /// <summary>Describes the VMAF logs after a failed measurement: each one missing, empty or with its size.</summary>
    private static string DescribeLogs(IReadOnlyList<string> paths) =>
        string.Join(", ", paths.Select(path =>
        {
            var file = new FileInfo(path);
            return !file.Exists ? $"{file.Name} missing"
                : file.Length == 0 ? $"{file.Name} empty"
                : $"{file.Name} {file.Length.ToString("N0", CultureInfo.InvariantCulture)} bytes";
        }));

    /// <summary>
    /// Returns the VMAF filter graph up to the model — of the analysis and of the verification alike, so that what was promised and what is
    /// verified are measured the same way (the 4K model for 2160p). Frames are paired by number on one time base: Matroska rounds the times
    /// to milliseconds, an MP4 keeps 1001/30000 — numbered in their own time bases the frames of the two sat a frame apart (measured on a
    /// GoPro clip: VMAF 61.5 instead of 99.96). HDR is tonemapped first.
    /// </summary>
    /// <param name="plan">The plan.</param>
    /// <returns>The graph without the closing options of <c>libvmaf</c>.</returns>
    internal static string VmafFilter(TranscodePlan plan)
    {
        var prepare = VmafPrepare(plan);
        return $"[0:v]settb=AVTB,setpts=N/FRAME_RATE/TB,{prepare}[d];[1:v]settb=AVTB,setpts=N/FRAME_RATE/TB,{prepare}[r];[d][r]libvmaf=model=version={VmafModel(plan)}";
    }

    /// <summary>Returns how both pictures are prepared for VMAF: HDR tonemapped, otherwise 10-bit 4:2:0.</summary>
    /// <param name="plan">The plan.</param>
    /// <returns>The filter chain.</returns>
    internal static string VmafPrepare(TranscodePlan plan) => plan.Hdr.IsHdr ? FfmpegCapturePlan.ZscaleHableChain : "format=yuv420p10le";

    /// <summary>Returns the VMAF model of the plan: the 4K model for 2160p.</summary>
    /// <param name="plan">The plan.</param>
    /// <returns>The model's version.</returns>
    internal static string VmafModel(TranscodePlan plan) => plan.Source.Resolution == ResolutionClass.Uhd2160 ? "vmaf_4k_v0.6.1" : "vmaf_v0.6.1";

    /// <summary>
    /// Returns whether VMAF is measured twice and the weaker counts: a 4K GoPro clip is measured
    /// with the 4K model and as watched on a 1080p screen (both scaled to 1080p, the 1080p model). On a forest clip the 4K model took
    /// AV1 60 (96.1, 89.4 on a 1080p screen) where the eye wanted 58 (98.3 / 95.3); on calm streets the 4K model is the stricter one.
    /// </summary>
    /// <param name="plan">The plan.</param>
    /// <returns><see langword="true"/> for a GoPro clip in 2160p without HDR.</returns>
    internal static bool MeasuresOnScreenToo(TranscodePlan plan) =>
        plan.GoPro is not null && plan.Source.Resolution == ResolutionClass.Uhd2160 && !plan.Hdr.IsHdr;

    /// <summary>
    /// Returns the FFmpeg arguments after the two inputs (the encode first, the reference second) that measure VMAF the way of the plan, and
    /// the logs they write (relative to the working directory — a path in a filter must not hold a drive letter).
    /// </summary>
    /// <param name="plan">The plan.</param>
    /// <param name="threads">libvmaf's threads.</param>
    /// <param name="log">The (first) log's file name.</param>
    /// <returns>The arguments and the logs; the weaker log's mean counts (<see cref="Weaker"/>).</returns>
    internal static VmafMeasure Vmaf(TranscodePlan plan, string threads, string log)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var options = $"n_threads={threads}:log_fmt=json:log_path=";
        if (!MeasuresOnScreenToo(plan))
        {
            return new VmafMeasure(["-lavfi", $"{VmafFilter(plan)}:{options}{log}", "-f", "null", "-"], [log]);
        }

        var screenLog = Path.GetFileNameWithoutExtension(log) + "-1080p" + Path.GetExtension(log);
        const string number = "settb=AVTB,setpts=N/FRAME_RATE/TB,format=yuv420p10le";
        const string screen = "scale=w=1920:h=1080:force_original_aspect_ratio=decrease:force_divisible_by=2:flags=bicubic";
        var graph = $"[0:v]{number},split=2[d][e];[1:v]{number},split=2[r][s];[e]{screen}[ds];[s]{screen}[rs];" +
                    $"[d][r]libvmaf=model=version=vmaf_4k_v0.6.1:{options}{log}[k];[ds][rs]libvmaf=model=version=vmaf_v0.6.1:{options}{screenLog}[h]";
        return new VmafMeasure(["-filter_complex", graph, "-map", "[k]", "-f", "null", "-", "-map", "[h]", "-f", "null", "-"], [log, screenLog]);
    }

    /// <summary>Returns the weaker of the measurements of one sample (the lower mean; its 1 % low and frames), or nothing when none was read.</summary>
    /// <param name="measured">The logs' contents parsed.</param>
    /// <returns>The weaker one.</returns>
    internal static (double? Mean, double? Low, IReadOnlyList<double> Frames) Weaker(IEnumerable<(double? Mean, double? Low, IReadOnlyList<double> Frames)> measured) =>
        measured.Where(one => one.Mean is not null).OrderBy(one => one.Mean).Cast<(double? Mean, double? Low, IReadOnlyList<double> Frames)?>().FirstOrDefault()
        ?? (null, null, []);

    private Task<bool> ExtractAsync(string ffmpeg, string input, string filter, string output, string folder, CancellationToken cancellationToken)
    {
        fileSystem.PrepareExternalOutput(output);
        return RunImageAsync(ffmpeg, ["-hide_banner", "-nostdin", "-y", "-v", "error", "-i", input, "-vf", filter, "-frames:v", "1", "-fps_mode", "passthrough", output], output, folder, cancellationToken);
    }

    private Task<bool> ExtractFilmFrameAsync(string ffmpeg, IReadOnlyList<string> seek, string input, string display, string output, string folder, CancellationToken cancellationToken)
    {
        fileSystem.PrepareExternalOutput(output);
        return RunImageAsync(ffmpeg,
            ["-hide_banner", "-nostdin", "-y", "-v", "error", .. seek, "-i", input, "-map", "0:v:0", "-vf", $"{display}format=rgb24", "-frames:v", "1", "-fps_mode", "passthrough", output],
            output, folder, cancellationToken);
    }

    private void RemoveOlderFrames(string folder)
    {
        foreach (var file in Directory.EnumerateFiles(folder, "*.png"))
        {
            try
            {
                fileSystem.DeleteFileIfExists(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Still written by a cancelled extraction — removed with the next frame.
                logger.LogDebug(ex, "Compare frame {File} not removed yet", file);
            }
        }
    }

    private async Task<bool> RunImageAsync(string ffmpeg, IReadOnlyList<string> arguments, string output, string folder, CancellationToken cancellationToken)
    {
        var result = await runner.RunAsync(new ProcessRequest(ffmpeg, arguments, folder, StepTimeout), null, cancellationToken).ConfigureAwait(false);
        if (!result.Succeeded || !File.Exists(output))
        {
            logger.LogWarning("Frame extraction failed for {Output}: {Error}", output, FirstLine(result.StandardError));
            return false;
        }

        return true;
    }

    private int? ProcessorsToUse()
    {
        var free = settings.Current.Encode?.LeaveCoresFree ?? 0;
        return free > 0 ? Math.Max(2, Environment.ProcessorCount - free) : null;
    }

    private static string Seconds(TimeSpan value) => value.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture);

    private static string FirstLine(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "no error output";

    private static Result<T> Fail<T>(string code, string message) => Result.Failure<T>(new Error(code, message));
}

/// <summary>A VMAF measurement: the FFmpeg arguments after the two inputs and the logs it writes (one, or two for a 4K GoPro clip).</summary>
/// <param name="Arguments">The arguments.</param>
/// <param name="Logs">The logs' file names (relative to the working directory).</param>
internal sealed record VmafMeasure(IReadOnlyList<string> Arguments, IReadOnlyList<string> Logs);
