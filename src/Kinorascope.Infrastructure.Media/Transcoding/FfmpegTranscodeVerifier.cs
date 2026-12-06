using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Kinorascope.Application.Transcoding;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Transcoding;
using Kinorascope.Infrastructure.FileSystem;
using Kinorascope.Infrastructure.Processes;

namespace Kinorascope.Infrastructure.Media.Transcoding;

/// <summary>
/// Verifies an encode against its source: duration ± 0.5 s, video, every kept track with language and
/// codec, chapters, attachments, video frame count, HDR10 / HDR10+ / Dolby Vision signalling, how far apart audio and video are
/// stored (seeking) and whether the audio starts in sync with the video as in the source, audio times that go back (compared with
/// the source), a full decode and VMAF on five samples that start between two frames (SDR only — VMAF is not defined for PQ).
/// Read only: the output and the source are only read; the VMAF logs go to the work folder, which is removed at the end (the app's
/// own files).
/// </summary>
/// <param name="locator">FFmpeg locator.</param>
/// <param name="runner">Short process runner.</param>
/// <param name="fileSystem">Guarded file system (work folder).</param>
/// <param name="logger">Logger.</param>
public sealed partial class FfmpegTranscodeVerifier(
    FfmpegToolLocator locator,
    ExternalProcessRunner runner,
    GuardedFileSystem fileSystem,
    ILogger<FfmpegTranscodeVerifier> logger) : ITranscodeVerifier
{
    /// <summary>Allowed duration difference.</summary>
    public static readonly TimeSpan DurationTolerance = TimeSpan.FromSeconds(0.5);

    /// <summary>
    /// Allowed change of an audio track's start against the video: well below what viewers notice (ITU-R BT.1359: sound later than
    /// the picture is noticed from about 125 ms, earlier from 45 ms); a converted track gains its codec's priming (AC-3 ≈ 5 ms).
    /// </summary>
    public static readonly TimeSpan AudioSyncTolerance = TimeSpan.FromMilliseconds(40);

    private const int VmafSamples = 5;
    private const string PictureLog = "picture.log";
    private const string SampleVmafLog = "vmaf-samples.json";
    private static readonly TimeSpan WholeVmafBelow = TimeSpan.FromMinutes(2);
    private const int MismatchesNamed = 4;
    private static readonly TimeSpan VmafSampleLength = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan CountTimeout = TimeSpan.FromMinutes(30); // a 60 GB remux on a hard disk takes minutes

    /// <inheritdoc />
    public async Task<TranscodeVerification> VerifyAsync(
        TranscodePlan plan,
        string outputPath,
        string workFolder,
        IProgress<TranscodeProgress> progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(progress);
        var checks = new List<string>();
        var warnings = new List<string>();
        var ffprobe = locator.FindFfprobe();
        var ffmpeg = locator.FindFfmpeg();
        if (ffprobe is null || ffmpeg is null)
        {
            const string missing = "FFmpeg / FFprobe not found — the output was not verified.";
            return new TranscodeVerification(checks, [missing], null, null) { NotVerified = [missing] };
        }

        fileSystem.CreateDirectory(workFolder);
        try
        {
            return await VerifyInAsync(plan, outputPath, workFolder, progress, ffprobe, ffmpeg, checks, warnings, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            try
            {
                fileSystem.DeleteDirectoryIfExists(workFolder); // the verifier's own VMAF logs
            }
            catch (IOException ex)
            {
                logger.LogWarning(ex, "The verification folder {Folder} could not be removed", workFolder);
            }
        }
    }

    private async Task<TranscodeVerification> VerifyInAsync(
        TranscodePlan plan,
        string outputPath,
        string workFolder,
        IProgress<TranscodeProgress> progress,
        string ffprobe,
        string ffmpeg,
        List<string> checks,
        List<string> warnings,
        CancellationToken cancellationToken)
    {
        // The output is finished: its size is what was written (shown during the verification instead of 0).
        var outputBytes = File.Exists(outputPath) ? new FileInfo(outputPath).Length : 0;
        progress.Report(new TranscodeProgress(1, 1, "Verifying the tracks and the frame count", 0, 0, TimeSpan.Zero, outputBytes) { Step = EncodeStep.VerifyStreams });
        var probe = await runner.RunAsync(
            new ProcessRequest(ffprobe, ["-v", "error", "-print_format", "json", "-show_format", "-show_streams", "-show_chapters", outputPath], workFolder, ProbeTimeout),
            null,
            cancellationToken).ConfigureAwait(false);
        var frame = await runner.RunAsync(
            new ProcessRequest(ffprobe, ["-v", "error", "-select_streams", "v:0", "-read_intervals", "%+#3", "-show_frames", "-show_entries", "frame=side_data_list", "-print_format", "json", outputPath],
                workFolder, ProbeTimeout),
            null,
            cancellationToken).ConfigureAwait(false);
        TranscodeSource output;
        try
        {
            output = TranscodeSourceParser.Parse(outputPath, new FileInfo(outputPath).Length, probe.StandardOutput, frame.Succeeded ? frame.StandardOutput : null);
        }
        catch (Exception ex) when (ex is JsonException or FormatException)
        {
            var unreadable = $"The output could not be read by FFprobe: {ex.Message}";
            return new TranscodeVerification(checks, [unreadable], null, null) { NotVerified = [unreadable] };
        }

        var notVerified = new List<string>();
        CompareStreams(plan, output, frame.StandardOutput, checks, warnings);
        CompareGoPro(plan, probe.StandardOutput, checks, warnings);
        await CompareFrameCountAsync(plan, output, ffprobe, workFolder, checks, warnings, cancellationToken).ConfigureAwait(false);
        var videoTimes = new List<double>();
        var order = await CompareAudioPlacementAsync(plan, output, outputBytes, ffprobe, workFolder, progress, videoTimes, checks, warnings, cancellationToken).ConfigureAwait(false);
        var fromSource = new HashSet<int>(await CompareAudioTimesAsync(plan, output, order, outputBytes, ffprobe, workFolder, progress, checks, warnings, cancellationToken).ConfigureAwait(false));
        if (await CompareVideoTimesAsync(plan, videoTimes, outputBytes, ffprobe, workFolder, progress, checks, warnings, cancellationToken).ConfigureAwait(false))
        {
            fromSource.Add(0); // the decode test's video
        }

        await DecodeTestAsync(outputPath, outputBytes, ffmpeg, workFolder, progress, fromSource, checks, warnings, cancellationToken).ConfigureAwait(false);

        // Every picture against the original's. A GoPro clip is never cut into parts and its VMAF already covers it. A film's VMAF is
        // measured in the same run, on frames chosen by their number and on one fixed clock: a seek into a Blu-ray m2ts landed seconds late, and
        // an XviD AVI and its encode name different frame rates — VMAF compared other pictures (29.0 and 82.9 for two encodes whose every
        // picture was the original's, 2026-11-27).
        var vmafWithPictures = !plan.Settings.CopyVideo && plan.GoPro is null && plan.Settings.VerifyWithVmaf && !plan.Hdr.IsHdr && plan.Source.Duration >= WholeVmafBelow;
        var samples = vmafWithPictures
            ? VmafSampleFrames(PartPolicy.EstimateFrames(plan.Source) ?? (long)(plan.Source.Duration.TotalSeconds * plan.Source.Video.FrameRate), plan.Source.Video.FrameRate)
            : [];
        var (picturesDiffer, vmafFrames) = !plan.Settings.CopyVideo && plan.GoPro is null
            ? await ComparePicturesAsync(plan, outputPath, outputBytes, ffmpeg, workFolder, progress, samples, checks, warnings, notVerified, cancellationToken).ConfigureAwait(false)
            : (false, null);
        if (picturesDiffer)
        {
            progress.Report(new TranscodeProgress(1, 1, "Verifying (every picture against the original) — FAILED", 0, 0, TimeSpan.Zero, outputBytes)
            {
                Step = EncodeStep.VerifyPictures,
                StepState = EncodeStepState.Failed,
                StepNote = notVerified.LastOrDefault(),
            });
        }

        double? mean = null;
        double? minimum = null;
        if (plan.Settings.CopyVideo)
        {
            // A copied video is the source's picture: every packet is compared instead of VMAF.
            await CompareCopiedVideoAsync(plan, outputPath, ffmpeg, workFolder, progress, outputBytes, checks, warnings, notVerified, cancellationToken).ConfigureAwait(false);
        }
        else if (picturesDiffer)
        {
            checks.Add("VMAF skipped: the pictures are not the original's at the places named above.");
            if (plan.Settings.VerifyWithVmaf && !plan.Hdr.IsHdr)
            {
                progress.Report(new TranscodeProgress(1, 1, "Verifying (VMAF) — skipped", 0, 0, TimeSpan.Zero, outputBytes)
                {
                    Step = EncodeStep.VerifyVmaf,
                    StepState = EncodeStepState.Skipped,
                    SkipReason = EncodeSkipReason.PicturesDiffer,
                });
            }
        }
        else if (samples.Count > 0)
        {
            progress.Report(new TranscodeProgress(1, 1, "Verifying (VMAF)", 0, 0, TimeSpan.Zero, outputBytes) { Step = EncodeStep.VerifyVmaf });
            (mean, minimum) = SampleVmaf(outputPath, vmafFrames, samples, checks, warnings);
        }
        else if (plan.Settings.VerifyWithVmaf && !plan.Hdr.IsHdr)
        {
            (mean, minimum) = await VmafAsync(plan, outputPath, outputBytes, ffmpeg, ffprobe, workFolder, progress, checks, warnings, cancellationToken).ConfigureAwait(false);
        }
        else if (plan.Settings.VerifyWithVmaf)
        {
            checks.Add("VMAF skipped: it is not defined for HDR (PQ) video.");
        }

        logger.LogInformation("Verified {Output}: {Checks} checks passed, {Warnings} warnings, VMAF {Vmaf}", outputPath, checks.Count, warnings.Count,
            mean?.ToString("0.0", CultureInfo.InvariantCulture) ?? "-");
        return new TranscodeVerification(checks, warnings, mean, minimum) { NotVerified = notVerified };
    }

    /// <summary>
    /// Compares every frame of the output with the same frame of the source at 160×90 in grey, paired by number
    /// (<see cref="PictureCheckPolicy"/>): the one check that sees a part holding the wrong pictures with correct times and a correct count.
    /// </summary>
    /// <returns>Whether pictures differ (not when the comparison could not run), and the VMAF of every sample frame in order when
    /// <paramref name="vmafSamples"/> asked for it (<see langword="null"/> when its log could not be read).</returns>
    private async Task<(bool Differ, IReadOnlyList<double>? VmafFrames)> ComparePicturesAsync(
        TranscodePlan plan,
        string outputPath,
        long outputBytes,
        string ffmpeg,
        string workFolder,
        IProgress<TranscodeProgress> progress,
        IReadOnlyList<VmafSampleRange> vmafSamples,
        List<string> checks,
        List<string> warnings,
        List<string> notVerified,
        CancellationToken cancellationToken)
    {
        const string Stage = "Verifying (every picture against the original)";
        var frameRate = plan.Source.Video.FrameRate > 0 ? plan.Source.Video.FrameRate : 24;
        progress.Report(new TranscodeProgress(1, 1, Stage, 0, 0, TimeSpan.Zero, outputBytes) { Step = EncodeStep.VerifyPictures });
        var parser = new FfmpegProgressParser();
        string? lastError = null;
        int exitCode;
        string[] graph = vmafSamples.Count == 0
            ? ["-lavfi", PictureCompareGraph(plan.Source.VideoIndex, PictureLog), "-f", "null", "-"]
            : ["-filter_complex", PictureAndVmafGraph(plan.Source.VideoIndex, PictureLog, vmafSamples, FfmpegSegmentEncoder.VmafPrepare(plan), FfmpegSegmentEncoder.VmafModel(plan),
                   Math.Max(1, Environment.ProcessorCount - 2).ToString(CultureInfo.InvariantCulture), SampleVmafLog),
               "-map", "[pictures]", "-f", "null", "-", "-map", "[quality]", "-f", "null", "-"];
        using (var process = LongRunningProcess.Start(
            new LongProcessRequest(ffmpeg, ["-hide_banner", "-nostdin", "-v", "error", "-nostats", "-progress", "pipe:1", "-i", outputPath, "-i", plan.Source.Path, .. graph], workFolder),
            line =>
            {
                if (parser.Feed(line) is { } block)
                {
                    progress.Report(new TranscodeProgress(1, 1, Stage, block.Frame, block.Fps, TimeSpan.FromSeconds(block.Frame / frameRate), outputBytes) { Step = EncodeStep.VerifyPictures });
                }
            },
            logger,
            line => lastError = string.IsNullOrWhiteSpace(line) ? lastError : line))
        {
            exitCode = await process.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        var path = Path.Combine(workFolder, PictureLog);
        var psnr = exitCode == 0 && File.Exists(path) ? ReadPsnrLog(File.ReadLines(path)) : [];
        var vmafLog = Path.Combine(workFolder, SampleVmafLog);
        IReadOnlyList<double>? vmafFrames = vmafSamples.Count > 0 && exitCode == 0 && File.Exists(vmafLog) ? ReadVmafFrames(File.ReadAllText(vmafLog)) : null;
        if (psnr.Count == 0)
        {
            var failed = string.Create(CultureInfo.InvariantCulture, $"the pictures could not be compared with the original (FFmpeg exit code {exitCode}{(lastError is null ? string.Empty : ": " + lastError)})");
            warnings.Add(failed);
            notVerified.Add(failed);
            return (false, vmafFrames);
        }

        var check = PictureCheckPolicy.Check(psnr, frameRate);
        logger.LogInformation("Pictures of {Output} against the original: {Frames} frames, typical {Typical:0.0} dB, lowest second {Lowest:0.0} dB, {Mismatches} stretch(es) that differ",
            outputPath, psnr.Count, check.TypicalPsnr, check.LowestPsnr, check.Mismatches.Count);
        if (check.Passed)
        {
            checks.Add(string.Create(CultureInfo.InvariantCulture, $"every picture is the original's, in its place ({psnr.Count:N0} frames compared, typically {check.TypicalPsnr:0} dB, lowest second {check.LowestPsnr:0} dB)"));
            return (false, vmafFrames);
        }

        var problem = "the pictures are not the original's at " + DescribeMismatches(check.Mismatches) + " — parts of the film are misplaced or damaged";
        warnings.Add(problem);
        notVerified.Add(problem);
        return (true, vmafFrames);
    }

    /// <summary>Builds the filter graph of the picture comparison (pure; tested): both videos small and grey, numbered on one time base.</summary>
    /// <param name="sourceVideoIndex">The source's video stream.</param>
    /// <param name="logName">The PSNR log, relative to the working directory (a drive's colon would split the filter's arguments).</param>
    /// <returns>The graph.</returns>
    internal static string PictureCompareGraph(int sourceVideoIndex, string logName)
    {
        static string Small(string input, string label) => $"[{input}]scale=160:90:flags=area,format=gray,settb=AVTB,setpts=N/25/TB[{label}]";
        return string.Create(CultureInfo.InvariantCulture, $"{Small("0:v:0", "encode")};{Small($"1:{sourceVideoIndex}", "original")};[encode][original]psnr=stats_file={logName}");
    }

    /// <summary>
    /// Builds the graph of the picture comparison with VMAF of the sample frames in the same run (pure; tested): each file decoded once from
    /// its start, the frames of the samples picked by their number — paired exactly as the picture comparison pairs them, never by a seek
    /// (a seek into a Blu-ray m2ts can land seconds later than asked) — and numbered on one fixed clock for both (numbered by each file's own
    /// frame rate, an XviD AVI at 2500000/104271 and its encode at 24000/1001 drifted apart in libvmaf's pairing). Outputs <c>[pictures]</c> and
    /// <c>[quality]</c>.
    /// </summary>
    /// <param name="sourceVideoIndex">The source's video stream.</param>
    /// <param name="pictureLog">The PSNR log, relative to the working directory.</param>
    /// <param name="samples">The sample frames.</param>
    /// <param name="prepare">How both pictures are prepared for VMAF (<see cref="FfmpegSegmentEncoder.VmafPrepare"/>).</param>
    /// <param name="model">The VMAF model (<see cref="FfmpegSegmentEncoder.VmafModel"/>).</param>
    /// <param name="threads">libvmaf's threads.</param>
    /// <param name="vmafLog">The VMAF log, relative to the working directory.</param>
    /// <returns>The graph.</returns>
    internal static string PictureAndVmafGraph(int sourceVideoIndex, string pictureLog, IReadOnlyList<VmafSampleRange> samples, string prepare, string model, string threads, string vmafLog)
    {
        ArgumentNullException.ThrowIfNull(samples);
        static string Small(string input, string label) => $"[{input}]scale=160:90:flags=area,format=gray,settb=AVTB,setpts=N/25/TB[{label}]";
        var pick = string.Join("+", samples.Select(sample => string.Create(CultureInfo.InvariantCulture, $"between(n\\,{sample.Start}\\,{sample.Start + sample.Count - 1})")));
        string Picked(string input, string label) => $"[{input}]select='{pick}',settb=AVTB,setpts=N/25/TB,{prepare}[{label}]";
        return string.Create(CultureInfo.InvariantCulture,
            $"[0:v:0]split=2[e][f];[1:{sourceVideoIndex}]split=2[o][p];{Small("e", "encode")};{Small("o", "original")};[encode][original]psnr=stats_file={pictureLog}[pictures];" +
            $"{Picked("f", "d")};{Picked("p", "r")};[d][r]libvmaf=model=version={model}:n_threads={threads}:log_fmt=json:log_path={vmafLog}[quality]");
    }

    /// <summary>
    /// Returns the frames of the VMAF samples (pure; tested): five places at 10 / 30 / 50 / 70 / 90 % of the film, each
    /// <see cref="VmafSampleLength"/> long, cut short at the film's end.
    /// </summary>
    /// <param name="frames">The film's frames (an estimate is good enough: the samples need not start on a scene).</param>
    /// <param name="frameRate">Frames per second; 24 when unknown.</param>
    /// <returns>The samples, or none without frames.</returns>
    internal static IReadOnlyList<VmafSampleRange> VmafSampleFrames(long frames, double frameRate)
    {
        if (frames <= 0)
        {
            return [];
        }

        var length = (int)Math.Max(1, Math.Round(VmafSampleLength.TotalSeconds * (frameRate > 0 ? frameRate : 24)));
        var samples = new List<VmafSampleRange>();
        for (var sample = 0; sample < VmafSamples; sample++)
        {
            var start = (long)(frames * (0.1 + (0.8 * sample / (VmafSamples - 1))));
            var count = (int)Math.Min(length, frames - start);
            if (count > 0)
            {
                samples.Add(new VmafSampleRange(start, count));
            }
        }

        return samples;
    }

    /// <summary>Reads every frame's VMAF from a libvmaf JSON log, in order (pure; tested).</summary>
    /// <param name="json">The log.</param>
    /// <returns>The scores, or <see langword="null"/> when the log cannot be read or holds no frame.</returns>
    internal static IReadOnlyList<double>? ReadVmafFrames(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var frames = document.RootElement.GetProperty("frames").EnumerateArray()
                .Select(frame => (Number: frame.TryGetProperty("frameNum", out var number) ? number.GetInt32() : 0, Score: frame.GetProperty("metrics").GetProperty("vmaf").GetDouble()))
                .OrderBy(frame => frame.Number)
                .Select(frame => frame.Score)
                .ToList();
            return frames.Count == 0 ? null : frames;
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    /// <summary>
    /// Splits the sample frames' VMAF into the samples' means (pure; tested): the frames come in the samples' order, each sample its
    /// count; a sample without frames (a short output) is left out.
    /// </summary>
    /// <param name="frames">Every sample frame's VMAF in order.</param>
    /// <param name="samples">The samples.</param>
    /// <returns>One mean per sample measured.</returns>
    internal static IReadOnlyList<double> SampleMeans(IReadOnlyList<double> frames, IReadOnlyList<VmafSampleRange> samples)
    {
        ArgumentNullException.ThrowIfNull(frames);
        ArgumentNullException.ThrowIfNull(samples);
        var means = new List<double>();
        var at = 0;
        foreach (var sample in samples)
        {
            var count = Math.Min(sample.Count, frames.Count - at);
            if (count <= 0)
            {
                break;
            }

            means.Add(frames.Skip(at).Take(count).Average());
            at += count;
        }

        return means;
    }

    private (double? Mean, double? Minimum) SampleVmaf(string outputPath, IReadOnlyList<double>? frames, IReadOnlyList<VmafSampleRange> samples, List<string> checks, List<string> warnings)
    {
        var scores = frames is null ? [] : SampleMeans(frames, samples);
        if (scores.Count == 0)
        {
            warnings.Add("VMAF could not be measured (its log could not be read)");
            return (null, null);
        }

        var mean = scores.Average();
        var minimum = scores.Min();
        logger.LogInformation("VMAF of {Output} on the frames of the picture check: {Samples}", outputPath,
            string.Join(", ", scores.Zip(samples, (score, sample) => string.Create(CultureInfo.InvariantCulture, $"frames {sample.Start:N0}+{sample.Count} {score:0.0}"))));
        Add(mean >= 90, $"VMAF {mean:0.0} (lowest sample {minimum:0.0})", $"VMAF only {mean:0.0} (lowest sample {minimum:0.0}) — visible loss is likely", checks, warnings);
        return (mean, minimum);
    }

    /// <summary>Reads the PSNR of every frame from FFmpeg's <c>psnr</c> log (pure; tested); identical frames (<c>inf</c>) count as 99 dB.</summary>
    /// <param name="lines">The log's lines.</param>
    /// <returns>One value per frame.</returns>
    internal static List<double> ReadPsnrLog(IEnumerable<string> lines)
    {
        const string Key = "psnr_avg:";
        var values = new List<double>();
        foreach (var line in lines)
        {
            var start = line.IndexOf(Key, StringComparison.Ordinal);
            if (start < 0)
            {
                continue;
            }

            var text = line.AsSpan(start + Key.Length);
            var end = text.IndexOf(' ');
            text = end < 0 ? text : text[..end];
            values.Add(double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : 99);
        }

        return values;
    }

    /// <summary>Names the stretches that differ, at most four (pure; tested).</summary>
    /// <param name="mismatches">The stretches.</param>
    /// <returns>E.g. <c>0:10:00–0:15:00 and 0:35:00–0:40:00</c>.</returns>
    internal static string DescribeMismatches(IReadOnlyList<PictureMismatch> mismatches)
    {
        static string Clock(TimeSpan value) => value.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture);
        var named = mismatches.Take(MismatchesNamed).Select(item => $"{Clock(item.Start)}–{Clock(item.End)}").ToList();
        var text = named.Count == 1 ? named[0] : string.Join(", ", named[..^1]) + " and " + named[^1];
        return mismatches.Count > MismatchesNamed ? string.Create(CultureInfo.InvariantCulture, $"{text} (and {mismatches.Count - MismatchesNamed} more)") : text;
    }

    /// <summary>Compares the output's streams with the plan (pure; tested).</summary>
    /// <param name="plan">The plan.</param>
    /// <param name="output">The probed output.</param>
    /// <param name="firstFramesJson">FFprobe JSON of the first output frames (HDR side data).</param>
    /// <param name="checks">Passed checks.</param>
    /// <param name="warnings">Failed checks.</param>
    internal static void CompareStreams(TranscodePlan plan, TranscodeSource output, string? firstFramesJson, List<string> checks, List<string> warnings)
    {
        var source = plan.Source;
        var difference = (output.Duration - source.Duration).Duration();
        Add(difference <= DurationTolerance, $"duration {Format(output.Duration)} (source {Format(source.Duration)})",
            $"duration differs by {difference.TotalSeconds:0.0} s ({Format(output.Duration)} vs {Format(source.Duration)})", checks, warnings);

        var video = output.Video;
        var (codec, codecName) = plan.Settings.CopyVideo ? (source.Video.Codec, source.Video.Codec.ToUpperInvariant())
            : plan.Settings.Encoder == VideoEncoder.SvtAv1 ? ("av1", "AV1") : ("hevc", "HEVC");

        // A picture turned by a quarter is encoded upright (width and height swapped); a copy keeps the source's size and its rotation.
        var upright = source.IsTurnedSideways && !plan.Settings.CopyVideo;
        var (width, height) = upright ? (source.Video.Height, source.Video.Width) : (source.Video.Width, source.Video.Height);
        Add(video.Codec == codec && video.Width == width && video.Height == height,
            $"video {codecName} {video.Width}×{video.Height} {video.BitDepth}-bit" + (upright ? $" (turned upright from {source.Video.Width}×{source.Video.Height})" : string.Empty),
            $"video is {video.Codec} {video.Width}×{video.Height} (expected {codecName} {width}×{height})", checks, warnings);
        if (plan.Settings.CopyVideo && source.IsTurnedSideways)
        {
            Add(output.Rotation == source.Rotation, $"rotation {output.Rotation}° kept", $"rotation {output.Rotation}° instead of {source.Rotation}°", checks, warnings);
        }

        CompareTracks(plan, output, TrackKind.Audio, checks, warnings);
        CompareTracks(plan, output, TrackKind.Subtitle, checks, warnings);
        if (source.ChapterCount > 0)
        {
            Add(output.ChapterCount == source.ChapterCount, $"{output.ChapterCount} chapters",
                $"{output.ChapterCount} chapters instead of {source.ChapterCount}", checks, warnings);
        }

        if (source.AttachmentCount > 0)
        {
            Add(output.AttachmentCount >= source.AttachmentCount, $"{output.AttachmentCount} attachments",
                $"{output.AttachmentCount} attachments instead of {source.AttachmentCount}", checks, warnings);
        }

        CompareHdr(plan, output, firstFramesJson ?? string.Empty, checks, warnings);
    }

    /// <summary>
    /// Checks what a GoPro encode keeps (pure; tested): the telemetry attachment and the recording date tag. Nothing is checked
    /// for other sources.
    /// </summary>
    /// <param name="plan">The plan.</param>
    /// <param name="outputJson">FFprobe JSON of the output (format and streams).</param>
    /// <param name="checks">Passed checks.</param>
    /// <param name="warnings">Failed checks.</param>
    internal static void CompareGoPro(TranscodePlan plan, string outputJson, List<string> checks, List<string> warnings)
    {
        if (plan.GoPro is not { } goPro)
        {
            return;
        }

        var attached = false;
        string? recorded = null;
        try
        {
            using var document = JsonDocument.Parse(outputJson);
            var root = document.RootElement;
            if (root.TryGetProperty("streams", out var streams))
            {
                attached = streams.EnumerateArray().Any(stream =>
                    stream.TryGetProperty("codec_type", out var type) && type.GetString() == "attachment" &&
                    stream.TryGetProperty("tags", out var tags) && tags.ValueKind == JsonValueKind.Object &&
                    tags.EnumerateObject().Any(tag => tag.Name.Equals("filename", StringComparison.OrdinalIgnoreCase) &&
                                                      string.Equals(tag.Value.GetString(), GoProPolicy.TelemetryAttachmentName, StringComparison.OrdinalIgnoreCase)));
            }

            if (root.TryGetProperty("format", out var format) && format.TryGetProperty("tags", out var formatTags) && formatTags.ValueKind == JsonValueKind.Object)
            {
                recorded = formatTags.EnumerateObject().FirstOrDefault(tag => tag.Name.Equals("DATE_RECORDED", StringComparison.OrdinalIgnoreCase)).Value is { ValueKind: JsonValueKind.String } value
                    ? value.GetString()
                    : null;
            }
        }
        catch (JsonException)
        {
            // Reported below as missing.
        }

        Add(attached, "GoPro telemetry attached", "the GoPro telemetry is not attached", checks, warnings);
        if (goPro.Date is { } date)
        {
            Add(recorded == date.TagValue, $"recorded {date.TagValue} ({date.Source switch { ShootDateSource.Gps => "GPS", ShootDateSource.Camera => "camera clock", _ => "folder name" }})",
                $"the recording date is {recorded ?? "missing"} instead of {date.TagValue}", checks, warnings);
        }
    }

    private static void CompareTracks(TranscodePlan plan, TranscodeSource output, TrackKind kind, List<string> checks, List<string> warnings)
    {
        var expected = plan.Tracks.Kept.Where(track => track.Track.Kind == kind).ToList();
        var actual = output.Tracks.Where(track => track.Kind == kind).ToList();
        var name = kind == TrackKind.Audio ? "audio" : "subtitle";
        if (expected.Count != actual.Count)
        {
            warnings.Add($"{actual.Count} {name} tracks instead of {expected.Count}");
            return;
        }

        var problems = new List<string>();
        for (var i = 0; i < expected.Count; i++)
        {
            var plan1 = expected[i];
            var track = actual[i];
            if (track.LanguageKey != plan1.Track.LanguageKey)
            {
                problems.Add($"{name} {i + 1}: language {track.LanguageKey} instead of {plan1.Track.LanguageKey}");
            }

            var codec = plan1.Action == TrackAction.Convert ? ConvertedCodecName(plan1.Codec) : plan1.Track.Codec;
            if (kind == TrackKind.Audio && !string.Equals(track.Codec, codec, StringComparison.OrdinalIgnoreCase))
            {
                problems.Add($"{name} {i + 1}: {track.Codec} instead of {codec}");
            }

            if (track.IsDefault != plan1.IsDefault)
            {
                problems.Add($"{name} {i + 1}: " + (plan1.IsDefault ? "not marked default" : "marked default although another is chosen"));
            }
        }

        if (problems.Count == 0)
        {
            checks.Add(expected.Count == 0
                ? $"no {name} tracks (as planned)"
                : $"{expected.Count} {name} track(s): {string.Join(", ", actual.Select(track => $"{track.LanguageKey} {track.Codec}" + (track.IsDefault ? " (default)" : string.Empty)))}");
        }
        else
        {
            warnings.AddRange(problems);
        }
    }

    private static void CompareHdr(TranscodePlan plan, TranscodeSource output, string firstFramesJson, List<string> checks, List<string> warnings)
    {
        var pq = string.Equals(output.Video.ColorTransfer, "smpte2084", StringComparison.OrdinalIgnoreCase);
        switch (plan.Hdr.BaseFormat)
        {
            case HdrFormat.Hdr10:
                Add(pq && output.Video.ColorPrimaries == "bt2020", "HDR10 signalling (BT.2020 / PQ)",
                    $"HDR signalling is missing (primaries {output.Video.ColorPrimaries ?? "-"}, transfer {output.Video.ColorTransfer ?? "-"}) — colours would look washed out",
                    checks, warnings);
                if (plan.Source.Hdr10?.MasterDisplay is not null)
                {
                    Add(output.Hdr10?.MasterDisplay is not null, "mastering display metadata", "the mastering display metadata is missing", checks, warnings);
                }

                break;
            case HdrFormat.Sdr:
                Add(!pq, "SDR signalling", "the output is tagged as PQ although the source is SDR", checks, warnings);
                break;
        }

        var dolbyVision = output.Video.HdrFormat == HdrFormat.DolbyVision;
        if (plan.Hdr.WritesDolbyVision)
        {
            Add(dolbyVision && output.Video.DolbyVisionProfile == 8 && firstFramesJson.Contains("Dolby Vision RPU", StringComparison.OrdinalIgnoreCase),
                $"Dolby Vision profile {output.Video.DolbyVisionProfile}.{output.Video.DolbyVisionBaseLayerCompatibilityId} with RPUs",
                "Dolby Vision was not kept (no DV configuration or no RPU in the first frames)", checks, warnings);
        }
        else if (dolbyVision)
        {
            warnings.Add("the output is labelled Dolby Vision although it was not kept");
        }

        if (plan.Hdr.Mode == HdrMode.KeepHdr10Plus)
        {
            Add(firstFramesJson.Contains("2094-40", StringComparison.OrdinalIgnoreCase) || firstFramesJson.Contains("HDR10+", StringComparison.OrdinalIgnoreCase),
                "HDR10+ dynamic metadata", "HDR10+ was not kept (no SMPTE 2094-40 metadata in the first frames)", checks, warnings);
        }
    }

    private async Task CompareFrameCountAsync(TranscodePlan plan, TranscodeSource output, string ffprobe, string workFolder, List<string> checks, List<string> warnings, CancellationToken cancellationToken)
    {
        if (await CountVideoPacketsAsync(output.Path, "v:0", ffprobe, workFolder, cancellationToken).ConfigureAwait(false) is not { } frames)
        {
            warnings.Add("the output's frame count could not be read");
            return;
        }

        // Without a believable frame count in the source's tags (missing, or stale on a cut copy) the source is counted too
        // (duration × frame rate is wrong for a video that starts late or lacks frames).
        var tagged = plan.Source.FrameCount is { } count && PartPolicy.EstimateFrames(plan.Source) == count ? count : (long?)null;
        var sourceFrames = tagged ??
                           await CountVideoPacketsAsync(plan.Source.Path, plan.Source.VideoIndex.ToString(CultureInfo.InvariantCulture), ffprobe, workFolder, cancellationToken).ConfigureAwait(false);
        if (sourceFrames is { } counted && frames != counted && IsPackedMpeg4(plan.Source) &&
            await CountDecodedFramesAsync(plan.Source.Path, plan.Source.VideoIndex, ffprobe, workFolder, cancellationToken).ConfigureAwait(false) is { } decoded)
        {
            // An XviD / DivX video's packets are not its pictures: a packet may hold two (packed B-frames) or none (a placeholder) —
            // A 720p XviD film: 213,083 packets, 213,082 pictures, all of them in the encode (2026-11-27).
            Add(frames == decoded,
                string.Create(CultureInfo.InvariantCulture, $"{frames:N0} video frames (= the source's {decoded:N0} pictures; its {counted:N0} packets are not one picture each)"),
                string.Create(CultureInfo.InvariantCulture, $"{frames:N0} video frames instead of the source's {decoded:N0} pictures"), checks, warnings);
            return;
        }

        if (sourceFrames is { } packets)
        {
            Add(frames == packets, string.Create(CultureInfo.InvariantCulture, $"{frames:N0} video frames (= source)"),
                string.Create(CultureInfo.InvariantCulture, $"{frames:N0} video frames instead of {packets:N0}"), checks, warnings);
            return;
        }

        var expected = plan.Source.Duration.TotalSeconds * plan.Source.Video.FrameRate;
        Add(expected <= 0 || Math.Abs(frames - expected) <= Math.Max(3, expected * 0.002), string.Create(CultureInfo.InvariantCulture, $"{frames:N0} video frames (≈ duration × frame rate)"),
            string.Create(CultureInfo.InvariantCulture, $"{frames:N0} video frames, about {expected:N0} expected"), checks, warnings);
    }

    /// <summary>Tells whether the source's video is MPEG-4 Part 2 (XviD / DivX), whose packets need not be one picture each (pure; tested).</summary>
    /// <param name="source">The source.</param>
    /// <returns><see langword="true"/> for FFmpeg's <c>mpeg4</c>.</returns>
    internal static bool IsPackedMpeg4(TranscodeSource source) => string.Equals(source.Video.Codec, "mpeg4", StringComparison.OrdinalIgnoreCase);

    private async Task<long?> CountDecodedFramesAsync(string path, int videoIndex, string ffprobe, string workFolder, CancellationToken cancellationToken)
    {
        // A whole decode: High QoS like the encode.
        var count = await LongRunningProcess.RunAsync(
            new LongProcessRequest(ffprobe,
                ["-v", "error", "-select_streams", videoIndex.ToString(CultureInfo.InvariantCulture), "-count_frames", "-show_entries", "stream=nb_read_frames", "-of", "csv=p=0", path],
                workFolder),
            CountTimeout,
            logger,
            cancellationToken).ConfigureAwait(false);
        return count.Succeeded && long.TryParse(count.StandardOutput.Trim().Split(',')[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var frames) ? frames : null;
    }

    private async Task<long?> CountVideoPacketsAsync(string path, string stream, string ffprobe, string workFolder, CancellationToken cancellationToken)
    {
        var count = await runner.RunAsync(
            new ProcessRequest(ffprobe, ["-v", "error", "-select_streams", stream, "-count_packets", "-show_entries", "stream=nb_read_packets", "-of", "csv=p=0", path], workFolder, CountTimeout),
            null,
            cancellationToken).ConfigureAwait(false);
        return count.Succeeded && long.TryParse(count.StandardOutput.Trim().Split(',')[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var frames) ? frames : null;
    }

    /// <summary>
    /// Reads every packet of the output in file order: how far apart the audio is stored from its video (a player that seeks must
    /// find both), whether each audio track starts as far from the video as in the source (lip sync), and where the
    /// audio's times go back.
    /// </summary>
    /// <returns>The output's times going back per stream, or <see langword="null"/> without audio or when the file could not be read.</returns>
    private async Task<TimestampOrder?> CompareAudioPlacementAsync(
        TranscodePlan plan,
        TranscodeSource output,
        long outputBytes,
        string ffprobe,
        string workFolder,
        IProgress<TranscodeProgress> progress,
        List<double> videoTimes,
        List<string> checks,
        List<string> warnings,
        CancellationToken cancellationToken)
    {
        var audio = output.Tracks.Where(track => track.Kind == TrackKind.Audio).ToList();
        if (audio.Count == 0)
        {
            return null;
        }

        var meter = new InterleaveMeter(output.VideoIndex, audio.Select(track => track.Index));
        var order = new TimestampOrder();
        var firsts = new Dictionary<int, double>();
        var lines = 0L;
        progress.Report(new TranscodeProgress(1, 1, "Verifying (audio placement)", 0, 0, TimeSpan.Zero, outputBytes) { Step = EncodeStep.VerifyAudio });
        using (var process = LongRunningProcess.Start(
            new LongProcessRequest(ffprobe, ["-v", "error", "-show_entries", "packet=stream_index,pts_time", "-of", "csv=p=0", output.Path], workFolder),
            line =>
            {
                if (ParsePacket(line) is not { } packet)
                {
                    return;
                }

                meter.Add(packet.Stream, packet.Time);
                order.Add(packet.Stream, packet.Time);
                if (packet.Stream == output.VideoIndex)
                {
                    videoTimes.Add(packet.Time);
                }

                firsts[packet.Stream] = firsts.TryGetValue(packet.Stream, out var first) ? Math.Min(first, packet.Time) : packet.Time;
                if (++lines % 50_000 == 0)
                {
                    progress.Report(new TranscodeProgress(1, 1, "Verifying (audio placement)", 0, 0, TimeSpan.FromSeconds(Math.Max(0, packet.Time)), outputBytes) { Step = EncodeStep.VerifyAudio });
                }
            },
            logger))
        {
            if (await process.WaitAsync(cancellationToken).ConfigureAwait(false) != 0)
            {
                warnings.Add("the placement of the audio in the file could not be read");
                return null;
            }
        }

        var distances = audio.Select(track => meter.Largest(track.Index) ?? 0).ToList();
        var largest = distances.Max();
        Add(largest <= EncodeStagePolicy.InterleaveLimit,
            string.Create(CultureInfo.InvariantCulture, $"audio stored next to its video (at most {largest:0.0} s apart) — seeking keeps the sound"),
            string.Create(CultureInfo.InvariantCulture, $"the audio is stored up to {largest:0} s away from its video — a player that seeks may lose the sound (remux with mkvmerge)"),
            checks, warnings);

        // Lip sync: each audio track's start against the video's, compared with the source.
        var headerStarts = await HeaderStartTimesAsync(plan.Source.Path, ffprobe, workFolder, cancellationToken).ConfigureAwait(false);
        var kept = plan.Tracks.Kept.Where(track => track.Track.Kind == TrackKind.Audio).ToList();
        if (kept.Count != audio.Count || !headerStarts.TryGetValue(plan.Source.VideoIndex, out var sourceVideo) || !firsts.TryGetValue(output.VideoIndex, out var outputVideo))
        {
            return order;
        }

        // An MPEG-4 Part 2 AVI's first packets have no time: the container starts at 0, yet its first picture is shown a frame later —
        // where the encode shows it.
        if (IsPackedMpeg4(plan.Source) &&
            await FirstPictureTimeAsync(plan.Source.Path, plan.Source.VideoIndex, ffprobe, workFolder, cancellationToken).ConfigureAwait(false) is { } firstPicture)
        {
            sourceVideo = firstPicture;
        }

        var worst = 0.0;
        var worstTrack = 0;
        for (var i = 0; i < kept.Count; i++)
        {
            // The source's sound starts at its earliest packet, as the encode's is read: an MP4's AAC starts with priming samples before 0
            // that its header's start leaves out, and the encode keeps that packet where it was.
            var sourceAudio = await FirstPacketTimeAsync(plan.Source.Path, kept[i].Track.Index, ffprobe, workFolder, cancellationToken).ConfigureAwait(false)
                ?? (headerStarts.TryGetValue(kept[i].Track.Index, out var header) ? header : (double?)null);
            if (sourceAudio is { } sourceStart && firsts.TryGetValue(audio[i].Index, out var outputAudio))
            {
                var difference = Math.Abs((outputAudio - outputVideo) - (sourceStart - sourceVideo));
                if (difference > worst)
                {
                    worst = difference;
                    worstTrack = i + 1;
                }
            }
        }

        Add(worst <= AudioSyncTolerance.TotalSeconds,
            string.Create(CultureInfo.InvariantCulture, $"audio in sync with the video (start within {worst * 1000:0} ms of the source)"),
            string.Create(CultureInfo.InvariantCulture, $"audio track {worstTrack} starts {worst * 1000:0} ms off its place against the video compared with the source"),
            checks, warnings);
        return order;
    }

    /// <summary>
    /// Audio tracks whose times go back somewhere: compared with the same track of the source (read only then — the whole file once).
    /// As in the source → a check, and the decode test leaves out FFmpeg's <i>non monotonically increasing dts</i> lines of that
    /// track; only in the encode → a warning.
    /// </summary>
    /// <returns>The decode test's stream numbers (1 = the first audio track) whose lines come from the source's times.</returns>
    private async Task<IReadOnlySet<int>> CompareAudioTimesAsync(
        TranscodePlan plan,
        TranscodeSource output,
        TimestampOrder? order,
        long outputBytes,
        string ffprobe,
        string workFolder,
        IProgress<TranscodeProgress> progress,
        List<string> checks,
        List<string> warnings,
        CancellationToken cancellationToken)
    {
        var fromSource = new HashSet<int>();
        var audio = output.Tracks.Where(track => track.Kind == TrackKind.Audio).ToList();
        var back = audio.Select(track => order?.Backwards(track.Index) ?? 0).ToList();
        if (back.All(count => count == 0))
        {
            return fromSource;
        }

        var kept = plan.Tracks.Kept.Where(track => track.Track.Kind == TrackKind.Audio).ToList();
        var source = kept.Count == audio.Count ? await SourceAudioOrderAsync(plan.Source.Path, outputBytes, ffprobe, workFolder, progress, cancellationToken).ConfigureAwait(false) : null;
        for (var i = 0; i < audio.Count; i++)
        {
            if (back[i] == 0)
            {
                continue;
            }

            var inSource = source?.Backwards(kept[i].Track.Index) ?? 0;
            var (passed, text) = DescribeAudioTimes(i + 1, back[i], inSource);
            Add(passed, text, text, checks, warnings);
            if (passed)
            {
                fromSource.Add(i + 1);
            }
        }

        return fromSource;
    }

    /// <summary>
    /// Video frames that share the time of another frame (shown twice): compared with the source's video (read only then). As in the
    /// source → a check, and the decode test leaves out FFmpeg's <i>non monotonically increasing dts</i> lines of the video
    /// (two films of 2026-11-27: the source's last frame has the time of the frame before); only in the encode → a warning.
    /// </summary>
    /// <returns><see langword="true"/> when the video's repeated times are the source's.</returns>
    private async Task<bool> CompareVideoTimesAsync(
        TranscodePlan plan,
        IReadOnlyList<double> videoTimes,
        long outputBytes,
        string ffprobe,
        string workFolder,
        IProgress<TranscodeProgress> progress,
        List<string> checks,
        List<string> warnings,
        CancellationToken cancellationToken)
    {
        var repeated = EncodeStagePolicy.RepeatedTimes(videoTimes);
        if (repeated == 0)
        {
            return false;
        }

        progress.Report(new TranscodeProgress(1, 1, "Verifying (the source's frame times)", 0, 0, TimeSpan.Zero, outputBytes) { Step = EncodeStep.VerifyAudio });
        var sourceTimes = new List<double>();
        using var process = LongRunningProcess.Start(
            new LongProcessRequest(ffprobe,
                ["-v", "error", "-select_streams", plan.Source.VideoIndex.ToString(CultureInfo.InvariantCulture), "-show_entries", "packet=stream_index,pts_time", "-of", "csv=p=0", plan.Source.Path],
                workFolder),
            line =>
            {
                if (ParsePacket(line) is { } packet)
                {
                    sourceTimes.Add(packet.Time);
                }
            },
            logger);
        int? inSource = await process.WaitAsync(cancellationToken).ConfigureAwait(false) == 0 ? EncodeStagePolicy.RepeatedTimes(sourceTimes) : null;
        var (passed, text) = DescribeVideoTimes(repeated, inSource);
        Add(passed, text, text, checks, warnings);
        return passed;
    }

    /// <summary>Describes video frames that share the time of another frame (pure; tested).</summary>
    /// <param name="encoded">Such frames in the encode.</param>
    /// <param name="source">Such frames in the source, or <see langword="null"/> when the source could not be read.</param>
    /// <returns>Whether they come from the source, and the text.</returns>
    internal static (bool FromSource, string Text) DescribeVideoTimes(int encoded, int? source) => source is { } count && count >= encoded
        ? (true, string.Create(CultureInfo.InvariantCulture, $"{encoded:N0} video frame(s) have the time of the frame before, as in the source ({count:N0}) — not caused by the encode"))
        : (false, string.Create(CultureInfo.InvariantCulture,
            $"{encoded:N0} video frame(s) have the time of the frame before — shown twice ({(source is { } some ? some.ToString("N0", CultureInfo.InvariantCulture) + " in the source" : "the source could not be read")})"));

    private async Task<TimestampOrder?> SourceAudioOrderAsync(string sourcePath, long outputBytes, string ffprobe, string workFolder, IProgress<TranscodeProgress> progress, CancellationToken cancellationToken)
    {
        var order = new TimestampOrder();
        var lines = 0L;
        using var process = LongRunningProcess.Start(
            new LongProcessRequest(ffprobe, ["-v", "error", "-select_streams", "a", "-show_entries", "packet=stream_index,pts_time", "-of", "csv=p=0", sourcePath], workFolder),
            line =>
            {
                if (ParsePacket(line) is not { } packet)
                {
                    return;
                }

                order.Add(packet.Stream, packet.Time);
                if (++lines % 50_000 == 0)
                {
                    progress.Report(new TranscodeProgress(1, 1, "Verifying (the source's audio times)", 0, 0, TimeSpan.FromSeconds(Math.Max(0, packet.Time)), outputBytes) { Step = EncodeStep.VerifyAudio });
                }
            },
            logger);
        return await process.WaitAsync(cancellationToken).ConfigureAwait(false) == 0 ? order : null;
    }

    /// <summary>Describes an audio track whose times go back (pure; tested).</summary>
    /// <param name="track">The track's number among the output's audio tracks (1 = first).</param>
    /// <param name="encoded">Places where the encode's times go back.</param>
    /// <param name="source">Places where the source track's times go back.</param>
    /// <returns>Whether it comes from the source, and the text.</returns>
    internal static (bool FromSource, string Text) DescribeAudioTimes(int track, int encoded, int source) => source > 0
        ? (true, string.Create(CultureInfo.InvariantCulture, $"audio track {track}: its times go back in {encoded:N0} place(s), as the source's do ({source:N0}) — not caused by the encode"))
        : (false, string.Create(CultureInfo.InvariantCulture, $"audio track {track}: its times go back in {encoded:N0} place(s), the source's do not — a player may skip or repeat sound there"));

    private async Task<double?> FirstPictureTimeAsync(string path, int videoIndex, string ffprobe, string workFolder, CancellationToken cancellationToken)
    {
        var result = await runner.RunAsync(
            new ProcessRequest(ffprobe,
                ["-v", "error", "-select_streams", videoIndex.ToString(CultureInfo.InvariantCulture), "-read_intervals", "%+#32", "-show_entries", "frame=best_effort_timestamp_time", "-of", "csv=p=0", path],
                workFolder, ProbeTimeout),
            null,
            cancellationToken).ConfigureAwait(false);
        return ParseFirstPictureTime(result.StandardOutput);
    }

    /// <summary>Reads the time of the first decoded picture from FFprobe's CSV output of its frames' times (pure; tested).</summary>
    /// <param name="output">One time per line.</param>
    /// <returns>The first picture's time in seconds, or <see langword="null"/> when it has none.</returns>
    internal static double? ParseFirstPictureTime(string output)
    {
        var first = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
        return first is not null && double.TryParse(first.Split(',')[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var time) ? time : null;
    }

    /// <summary>Reads a stream's start from FFprobe's CSV output of its first packets' times: the earliest of them (pure; tested).</summary>
    /// <param name="output">One time per line; a packet without a time says <c>N/A</c>.</param>
    /// <returns>The earliest time in seconds, or <see langword="null"/> when no packet has one.</returns>
    internal static double? ParseFirstPacketTime(string output)
    {
        double? earliest = null;
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (double.TryParse(line.Split(',')[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var time) && (earliest is null || time < earliest))
            {
                earliest = time;
            }
        }

        return earliest;
    }

    private async Task<double?> FirstPacketTimeAsync(string path, int streamIndex, string ffprobe, string workFolder, CancellationToken cancellationToken)
    {
        var result = await runner.RunAsync(
            new ProcessRequest(ffprobe,
                ["-v", "error", "-select_streams", streamIndex.ToString(CultureInfo.InvariantCulture), "-read_intervals", "%+#32", "-show_entries", "packet=pts_time", "-of", "csv=p=0", path],
                workFolder, ProbeTimeout),
            null,
            cancellationToken).ConfigureAwait(false);
        return ParseFirstPacketTime(result.StandardOutput);
    }

    private async Task<Dictionary<int, double>> HeaderStartTimesAsync(string path, string ffprobe, string workFolder, CancellationToken cancellationToken)
    {
        var result = await runner.RunAsync(
            new ProcessRequest(ffprobe, ["-v", "error", "-show_entries", "stream=index,start_time", "-of", "csv=p=0", path], workFolder, ProbeTimeout),
            null,
            cancellationToken).ConfigureAwait(false);
        var starts = new Dictionary<int, double>();
        foreach (var line in result.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (ParsePacket(line) is { } stream)
            {
                starts[stream.Stream] = stream.Time;
            }
        }

        return starts;
    }

    /// <summary>Reads a <c>stream_index,time</c> line of FFprobe's CSV output.</summary>
    /// <param name="line">The line.</param>
    /// <returns>The stream and time, or <see langword="null"/> (no time).</returns>
    internal static (int Stream, double Time)? ParsePacket(string line)
    {
        var fields = line.Trim().TrimEnd(',').Split(',');
        return fields.Length >= 2 &&
               int.TryParse(fields[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var stream) &&
               double.TryParse(fields[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var time)
            ? (stream, time)
            : null;
    }

    /// <summary>
    /// Decodes the video and every audio track to nothing; every error line counts except FFmpeg's <i>non monotonically increasing
    /// dts</i> for an audio track whose times go back as the source's do (<see cref="CompareAudioTimesAsync"/>).
    /// </summary>
    private async Task DecodeTestAsync(
        string outputPath,
        long outputBytes,
        string ffmpeg,
        string workFolder,
        IProgress<TranscodeProgress> progress,
        IReadOnlySet<int> fromSource,
        List<string> checks,
        List<string> warnings,
        CancellationToken cancellationToken)
    {
        var parser = new FfmpegProgressParser();
        var errors = new List<string>();
        var errorCount = 0;
        var leftOut = 0;
        int exitCode;
        progress.Report(new TranscodeProgress(1, 1, "Verifying (decode test)", 0, 0, TimeSpan.Zero, outputBytes) { Step = EncodeStep.VerifyDecode });
        using (var process = LongRunningProcess.Start(
            new LongProcessRequest(ffmpeg, ["-hide_banner", "-nostdin", "-v", "error", "-nostats", "-progress", "pipe:1", "-i", outputPath, "-map", "0:v:0", "-map", "0:a?", "-f", "null", "-"], workFolder),
            line =>
            {
                if (parser.Feed(line) is { } block)
                {
                    progress.Report(new TranscodeProgress(1, 1, "Verifying (decode test)", block.Frame, block.Fps, block.OutTime, outputBytes) { Step = EncodeStep.VerifyDecode });
                }
            },
            logger,
            line =>
            {
                lock (errors)
                {
                    if (string.IsNullOrWhiteSpace(line))
                    {
                        return;
                    }

                    if (IsSourceTimeLine(line, fromSource))
                    {
                        leftOut++;
                        return;
                    }

                    if (errors.Count < 3)
                    {
                        errors.Add(line);
                    }

                    errorCount++;
                }
            }))
        {
            exitCode = await process.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        lock (errors)
        {
            var clean = leftOut == 0
                ? "the whole file decodes without errors"
                : string.Create(CultureInfo.InvariantCulture, $"the whole file decodes without errors (left out: {leftOut:N0} line(s) about times kept from the source)");
            Add(exitCode == 0 && errorCount == 0, clean,
                string.Create(CultureInfo.InvariantCulture, $"the decode test reported {errorCount:N0} error line(s): {string.Join(" | ", errors)}"), checks, warnings);
        }
    }

    /// <summary>Tells whether a decode-test line is FFmpeg's complaint about times going back in one of the given streams (pure; tested).</summary>
    /// <param name="line">The stderr line.</param>
    /// <param name="streams">The decode test's stream numbers whose times go back as in the source.</param>
    /// <returns><see langword="true"/> when the line can be left out.</returns>
    internal static bool IsSourceTimeLine(string line, IReadOnlySet<int> streams) =>
        streams.Count > 0 && DtsBackLine().Match(line) is { Success: true } match &&
        int.TryParse(match.Groups["stream"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var stream) && streams.Contains(stream);

    [GeneratedRegex(@"non monotonically increasing dts to muxer in stream (?<stream>\d+):", RegexOptions.CultureInvariant)]
    private static partial Regex DtsBackLine();

    private async Task<(double? Mean, double? Minimum)> VmafAsync(
        TranscodePlan plan,
        string outputPath,
        long outputBytes,
        string ffmpeg,
        string ffprobe,
        string workFolder,
        IProgress<TranscodeProgress> progress,
        List<string> checks,
        List<string> warnings,
        CancellationToken cancellationToken)
    {
        var duration = plan.Source.Duration;
        if (duration <= TimeSpan.Zero)
        {
            return (null, null);
        }

        // A short source (a GoPro clip) is measured whole in one sample; a longer one at five places.
        var whole = duration < WholeVmafBelow;
        var samples = whole ? 1 : VmafSamples;
        var scores = new List<double>();
        string? failure = null;
        for (var sample = 0; sample < samples; sample++)
        {
            var target = duration.TotalSeconds * (0.1 + (0.8 * sample / (VmafSamples - 1)));
            var start = whole ? 0 : await SampleStartAsync(plan, target, ffprobe, workFolder, cancellationToken).ConfigureAwait(false);
            progress.Report(new TranscodeProgress(sample + 1, samples, "Verifying (VMAF)", 0, 0, TimeSpan.FromSeconds(start), outputBytes) { Step = EncodeStep.VerifyVmaf });
            var log = $"vmaf-{sample + 1}.json";
            var seconds = start.ToString("0.###", CultureInfo.InvariantCulture);
            var measured = TimeSpan.FromSeconds(whole ? Math.Ceiling(duration.TotalSeconds) + 1 : VmafSampleLength.TotalSeconds);
            var length = measured.TotalSeconds.ToString("0", CultureInfo.InvariantCulture);
            var threads = Math.Max(1, Environment.ProcessorCount - 2).ToString(CultureInfo.InvariantCulture);

            // Paired by frame number on one time base (an encode shifts some timestamps; libvmaf's frame sync would compare different
            // pictures), measured the way of the analysis — its own graph and model; a 4K GoPro clip twice, the weaker counts. High QoS
            // like the encode, the time limit by the length measured (two whole 4K clips of 90 / 105 s ran out of ten minutes while the
            // app was in the background).
            var measure = FfmpegSegmentEncoder.Vmaf(plan, threads, log);
            var result = await LongRunningProcess.RunAsync(
                new LongProcessRequest(
                    ffmpeg,
                    ["-hide_banner", "-nostdin", "-v", "error", "-ss", seconds, "-t", length, "-i", outputPath, "-ss", seconds, "-t", length, "-i", plan.Source.Path,
                     .. measure.Arguments],
                    workFolder),
                FfmpegSegmentEncoder.VmafTimeout(measured),
                logger,
                cancellationToken).ConfigureAwait(false);
            var read = measure.Logs.Select(name => ReadVmaf(Path.Combine(workFolder, name))).ToList();
            if (result.Succeeded && read.All(value => value is not null))
            {
                scores.Add(read.Min()!.Value);
                continue;
            }

            failure = result.TimedOut
                ? string.Create(CultureInfo.InvariantCulture, $"stopped after its time limit of {FfmpegSegmentEncoder.VmafTimeout(measured).TotalMinutes:0} min")
                : result.ExitCode != 0 ? string.Create(CultureInfo.InvariantCulture, $"FFmpeg exit code {result.ExitCode}") : "its log could not be read";
            logger.LogWarning("VMAF sample {Sample} of {Output} at {Start} s failed: {Failure}; {Error}", sample + 1, outputPath, seconds, failure,
                result.StandardError.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "no error output");
        }

        if (scores.Count == 0)
        {
            warnings.Add(failure is null ? "VMAF could not be measured" : $"VMAF could not be measured ({failure})");
            return (null, null);
        }

        var mean = scores.Average();
        var minimum = scores.Min();
        Add(mean >= 90, $"VMAF {mean:0.0} (lowest sample {minimum:0.0})", $"VMAF only {mean:0.0} (lowest sample {minimum:0.0}) — visible loss is likely", checks, warnings);
        return (mean, minimum);
    }

    /// <summary>
    /// Returns a VMAF sample's start half way between two of the source's frames (<see cref="EncodeStagePolicy.SampleStart"/>), read
    /// around the target; the target itself when FFprobe cannot tell.
    /// </summary>
    private async Task<double> SampleStartAsync(TranscodePlan plan, double target, string ffprobe, string workFolder, CancellationToken cancellationToken)
    {
        // An absolute end: "+2" would count from the key frame FFprobe seeks to (seconds before the target).
        var from = Math.Max(0, target - 1).ToString("0.###", CultureInfo.InvariantCulture);
        var to = (target + 1).ToString("0.###", CultureInfo.InvariantCulture);
        var result = await runner.RunAsync(
            new ProcessRequest(ffprobe,
                ["-v", "error", "-select_streams", plan.Source.VideoIndex.ToString(CultureInfo.InvariantCulture), "-read_intervals", $"{from}%{to}", "-show_entries", "packet=pts_time", "-of", "csv=p=0", plan.Source.Path],
                workFolder, ProbeTimeout),
            null,
            cancellationToken).ConfigureAwait(false);
        if (!result.Succeeded)
        {
            return target;
        }

        var times = result.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => double.TryParse(line.TrimEnd(','), NumberStyles.Float, CultureInfo.InvariantCulture, out var time) ? time : (double?)null)
            .OfType<double>();
        return EncodeStagePolicy.SampleStart(times, target) ?? target;
    }

    /// <summary>Reads the pooled VMAF mean from a libvmaf JSON log.</summary>
    /// <param name="path">The log.</param>
    /// <returns>The mean, or <see langword="null"/>.</returns>
    internal static double? ReadVmaf(string path)
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            return document.RootElement.GetProperty("pooled_metrics").GetProperty("vmaf").GetProperty("mean").GetDouble();
        }
        catch (Exception ex) when (ex is IOException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// Compares the copied video with the source's picture by picture: an MD5 of every decoded frame (FFmpeg's <c>streamhash</c>), both files at
    /// once. The packets themselves are not compared — mkvmerge writes the parameter sets in front of every keyframe (measured on a GoPro clip:
    /// the keyframes 92 bytes longer, every other packet and every decoded frame the same).
    /// </summary>
    private async Task CompareCopiedVideoAsync(
        TranscodePlan plan,
        string outputPath,
        string ffmpeg,
        string workFolder,
        IProgress<TranscodeProgress> progress,
        long outputBytes,
        List<string> checks,
        List<string> warnings,
        List<string> notVerified,
        CancellationToken cancellationToken)
    {
        progress.Report(new TranscodeProgress(1, 1, "Verifying (the copied picture)", 0, 0, TimeSpan.Zero, outputBytes) { Step = EncodeStep.VerifyCopiedPicture });
        var hashes = await Task.WhenAll(
            PictureHashAsync(ffmpeg, plan.Source.Path, $"0:{plan.Source.VideoIndex}", workFolder, cancellationToken),
            PictureHashAsync(ffmpeg, outputPath, "0:v:0", workFolder, cancellationToken)).ConfigureAwait(false);
        var (source, output) = (hashes[0], hashes[1]);
        var problem = source is null || output is null ? "the copied video could not be compared with the source's" : "the copied video's pictures differ from the source's";
        Add(source is not null && source == output, $"video copied unchanged — every frame the source's picture (MD5 {source})", problem, checks, warnings);
        if (source is null || source != output)
        {
            notVerified.Add(problem);
        }
    }

    private async Task<string?> PictureHashAsync(string ffmpeg, string path, string stream, string workFolder, CancellationToken cancellationToken)
    {
        // A whole decode: High QoS like the encode (a background app's plain child runs on the efficiency cores).
        var result = await LongRunningProcess.RunAsync(
            new LongProcessRequest(ffmpeg, ["-hide_banner", "-nostdin", "-v", "error", "-i", path, "-map", stream, "-f", "streamhash", "-hash", "md5", "-"], workFolder),
            CountTimeout,
            logger,
            cancellationToken).ConfigureAwait(false);
        return result.Succeeded ? StreamHash(result.StandardOutput) : null;
    }

    /// <summary>Reads the hash of FFmpeg's <c>streamhash</c> output (<c>0,v,MD5=…</c>).</summary>
    /// <param name="output">The output.</param>
    /// <returns>The hash, or <see langword="null"/>.</returns>
    internal static string? StreamHash(string output)
    {
        var line = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault(text => text.Contains('=', StringComparison.Ordinal));
        return line is null ? null : line[(line.LastIndexOf('=') + 1)..];
    }

    private static void Add(bool passed, string check, string warning, List<string> checks, List<string> warnings)
    {
        if (passed)
        {
            checks.Add(check);
        }
        else
        {
            warnings.Add(warning);
        }
    }

    private static string ConvertedCodecName(AudioCodec? codec) => codec switch
    {
        AudioCodec.Eac3 => "eac3",
        AudioCodec.Opus => "opus",
        AudioCodec.Aac => "aac",
        _ => "ac3",
    };

    private static string Format(TimeSpan value) => value.ToString(@"h\:mm\:ss\.f", CultureInfo.InvariantCulture);
}

/// <summary>The frames of one VMAF sample of the verification: the first frame's number (0-based, in decode order of the whole file) and how many.</summary>
/// <param name="Start">The first frame.</param>
/// <param name="Count">Frames.</param>
internal readonly record struct VmafSampleRange(long Start, int Count);
