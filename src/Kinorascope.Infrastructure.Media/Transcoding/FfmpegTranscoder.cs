using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Kinorascope.Application.Settings;
using Kinorascope.Application.Transcoding;
using Kinorascope.Domain.Common;
using Kinorascope.Domain.Transcoding;
using Kinorascope.Infrastructure.FileSystem;
using Kinorascope.Infrastructure.Media.Tools;
using Kinorascope.Infrastructure.Processes;

namespace Kinorascope.Infrastructure.Media.Transcoding;

/// <summary>
/// Runs a full encode in stages: (0) one read of the source for
/// every stream's packets and the video's real frame times; (1) every kept audio track and (2) every kept subtitle track into a
/// file of its own, each compared with its source track; (3) the video alone — in parts of five minutes of film placed on the real
/// frame times (resumable: finished parts survive closing the app, a crash or a power cut; several at once when one leaves most of
/// the processor idle) or in one piece (two-pass, HDR10+, variable frame rate) — joined and compared frame by frame with
/// the source's times; (4) mkvmerge puts the video, the tracks and
/// the source's chapters, attachments and tags together into the <c>.partial.mkv</c> (interleaved by time, so seeking keeps the
/// sound), which is renamed when finished. Optional HDR10+ / Dolby Vision profile 7 metadata steps run around the video. Every
/// process runs below normal priority with High QoS, can be paused (suspended) and is written to the encode's log. A finished
/// stage is kept in the work folder and reused by the next attempt; the app removes its own work folder when the encode is
/// finished or <see cref="DiscardProgress"/> is called, and only its own unfinished output on failure.
/// </summary>
/// <param name="ffmpegLocator">FFmpeg locator.</param>
/// <param name="tools">Helper tool locator.</param>
/// <param name="processes">Short process runner (frame counts).</param>
/// <param name="fileSystem">Guarded file system (Rule #1).</param>
/// <param name="settings">Settings (cores left free, parts at once).</param>
/// <param name="logger">Logger.</param>
public sealed class FfmpegTranscoder(
    FfmpegToolLocator ffmpegLocator,
    HelperToolLocator tools,
    ExternalProcessRunner processes,
    GuardedFileSystem fileSystem,
    ISettingsStore settings,
    ILogger<FfmpegTranscoder> logger) : ITranscoder
{
    private const string Hdr10PlusJson = "hdr10plus.json";
    private const string RpuFile = "RPU.bin";
    private const string ManifestFile = "parts.json";
    private const string StagesFile = "stages.json";

    /// <summary>The stage of the video encoded again in one piece after its parts were discarded.</summary>
    private const string AgainInOnePieceStage = "Encoding the video again in one piece";
    private const string ScanFile = "source-scan.json";
    private const string ConcatFile = "parts.ffconcat";
    private const string VideoFile = "video.mkv";
    private const int ManifestVersion = 2;
    private const int ScanVersion = 1;
    private static readonly TimeSpan CountTimeout = TimeSpan.FromMinutes(10);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private static readonly JsonSerializerOptions CompactJson = new(JsonSerializerDefaults.Web);

    /// <inheritdoc />
    public IReadOnlyList<string> Describe(TranscodePlan plan, TranscodeTargets targets)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(targets);
        var ffmpeg = ffmpegLocator.FindFfmpeg() ?? "ffmpeg";
        var ffprobe = ffmpegLocator.FindFfprobe() ?? "ffprobe";
        var mkvmerge = tools.Find(HelperTool.MkvToolNix).Path ?? "mkvmerge";
        var paths = Paths(plan, targets);
        var lines = new List<string>();
        if (plan.Hdr.Mode == HdrMode.KeepHdr10Plus)
        {
            lines.Add($"hdr10plus_tool extract \"{plan.Source.Path}\" -o {Hdr10PlusJson}");
        }

        if (plan.Hdr.Mode == HdrMode.ConvertDolbyVisionProfile7)
        {
            lines.Add($"dovi_tool -m 2 extract-rpu \"{plan.Source.Path}\" -o {RpuFile}");
        }

        lines.Add("# 1. Read the source once: every stream's packets and the video's real frame times");
        lines.Add(CommandLine(ffprobe, ScanArguments(plan.Source.Path)));
        foreach (var kind in new[] { TrackKind.Audio, TrackKind.Subtitle })
        {
            var files = plan.Tracks.Kept.Where(track => track.Track.Kind == kind).Select(TrackFile.For).ToList();
            lines.Add(kind == TrackKind.Audio ? "# 2. Audio — every kept track into its own file:" : "# 3. Subtitles — every kept track into its own file:");
            lines.Add(files.Count == 0 ? "#    (none)" : CommandLine(ffmpeg, FfmpegTranscodeCommandBuilder.BuildTracks(plan, files)));
        }

        if (plan.GoPro is { } goPro)
        {
            lines.Add($"#    GoPro: the telemetry and timecode into their own file (attached), recording date {goPro.Date?.TagValue ?? "unknown"}, {goPro.Tags.Count} tags ({MkvMergeCommandBuilder.TagsFile})" +
                      (goPro.HasHiLights ? $", {goPro.HiLights!.Count} HiLight mark(s) as chapters ({MkvMergeCommandBuilder.ChaptersFile}):" : ":"));
            lines.Add(CommandLine(ffmpeg, FfmpegTranscodeCommandBuilder.BuildTelemetry(plan, MkvMergeCommandBuilder.TelemetryFile)));
        }

        if (PartsOf(plan) is { } parts)
        {
            var shown = parts.Count > 1 ? parts[1] : parts[0];
            lines.Add($"# 4. Video in {parts.Count} part(s) of {PartLength.TotalMinutes:0} min (resumable; each part starts at the source's real frame time); part {shown.Number} of {parts.Count}:");
            lines.Add(CommandLine(ffmpeg, FfmpegTranscodeCommandBuilder.BuildPart(plan, paths with { OutputPath = PartFileName(shown.Number) }, shown)));
            lines.Add("#    Join the parts (no re-encode):");
            lines.Add(CommandLine(ffmpeg, FfmpegTranscodeCommandBuilder.BuildVideoJoin(plan, ConcatFile, VideoFile)));
        }
        else
        {
            lines.Add($"# 4. Video in one piece: {PartPolicy.OnePieceReason(plan)}.");
            var video = paths with { OutputPath = VideoFile };
            if (plan.IsTwoPass)
            {
                lines.Add(CommandLine(ffmpeg, FfmpegTranscodeCommandBuilder.Build(plan, video, TranscodePass.First, film: true)));
                lines.Add(CommandLine(ffmpeg, FfmpegTranscodeCommandBuilder.Build(plan, video, TranscodePass.Second, film: true)));
            }
            else
            {
                lines.Add(CommandLine(ffmpeg, FfmpegTranscodeCommandBuilder.Build(plan, video, TranscodePass.Single, film: true)));
            }
        }

        var rawVideo = plan.Hdr.Mode == HdrMode.ConvertDolbyVisionProfile7;
        if (rawVideo)
        {
            lines.Add("dovi_tool inject-rpu -i video.hevc --rpu-in RPU.bin -o dv.hevc");
        }

        lines.Add("# 5. Put everything together (interleaved by time, chapters, attachments and tags from the source):");
        lines.Add(CommandLine(mkvmerge, MkvMergeCommandBuilder.Build(plan, rawVideo ? "dv.hevc" : VideoFile, rawVideo, [.. plan.Tracks.Kept.Select(TrackFile.For)], targets.PartialPath)));
        return lines;
    }

    /// <inheritdoc />
    public ITranscodeRun Start(TranscodePlan plan, TranscodeTargets targets, IProgress<TranscodeProgress> progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(targets);
        ArgumentNullException.ThrowIfNull(progress);
        var run = new Run();
        run.Completion = Task.Run(() => RunAsync(plan, targets, progress, run, cancellationToken), CancellationToken.None);
        return run;
    }

    /// <inheritdoc />
    public TranscodeResumeState? GetResumeState(string workFolder)
    {
        var manifest = ReadManifest(workFolder);
        if (manifest is not { OnePiece: false } || manifest.Finished.Count == 0)
        {
            return null;
        }

        return new TranscodeResumeState(manifest.Finished.Count, manifest.Parts, manifest.Finished.Sum(part => part.Frames), manifest.TotalFrames,
            TimeSpan.FromSeconds(manifest.EncodeSeconds()), manifest.Finished.Sum(part => part.Bytes));
    }

    /// <inheritdoc />
    public void DiscardProgress(string workFolder)
    {
        try
        {
            fileSystem.DeleteDirectoryIfExists(workFolder); // the app's own parts and temporary files
        }
        catch (IOException ex)
        {
            logger.LogWarning(ex, "The work folder {Folder} could not be removed", workFolder);
        }
    }

    /// <inheritdoc />
    public string MarkNotVerified(string outputPath)
    {
        ArgumentException.ThrowIfNullOrEmpty(outputPath);
        try
        {
            var number = 1;
            var marked = OutputNamingPolicy.NotVerifiedPath(outputPath);
            while (File.Exists(marked))
            {
                marked = OutputNamingPolicy.NotVerifiedPath(outputPath, ++number); // an earlier attempt's file stays as it is
            }

            fileSystem.MoveOwnFile(outputPath, marked);
            logger.LogInformation("{Output} did not pass the check against the original: it is now {Marked}", outputPath, marked);
            return marked;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "{Output} did not pass the check against the original, but it could not be renamed", outputPath);
            return outputPath;
        }
    }

    /// <inheritdoc />
    public Result<string> UnmarkNotVerified(string markedPath)
    {
        ArgumentException.ThrowIfNullOrEmpty(markedPath);
        var plain = OutputNamingPolicy.WithoutNotVerified(markedPath);
        if (string.Equals(plain, markedPath, StringComparison.OrdinalIgnoreCase))
        {
            return Result.Success(markedPath); // never renamed (the rename failed when it was marked)
        }

        if (!File.Exists(markedPath))
        {
            return Result.Failure<string>(new Error("Transcode.OutputGone", $"The file is no longer there: {markedPath}"));
        }

        if (File.Exists(plain))
        {
            return Result.Failure<string>(new Error("Transcode.PlainNameTaken",
                $"A file with the name it would get is already there: {plain} — move or rename that one first; no file is ever overwritten."));
        }

        try
        {
            fileSystem.MoveOwnFile(markedPath, plain);
            logger.LogInformation("{Marked} kept by the user although it did not pass the check: it is now {Plain}", markedPath, plain);
            return Result.Success(plain);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "{Marked} could not be renamed to {Plain}", markedPath, plain);
            return Result.Failure<string>(new Error("Transcode.RenameFailed", $"The file could not be renamed ({ex.Message}) — is it open in a player?"));
        }
    }

    /// <summary>Gets the length of one part in film time (shorter in tests).</summary>
    internal TimeSpan PartLength { get; init; } = PartPolicy.PartLength;

    /// <summary>Gets what a test adds to a part's first picture (part number, attempt → seconds): a seek that lands late cannot be made on demand.</summary>
    internal Func<int, int, double>? FirstPictureShift { get; init; }

    /// <summary>Gets what a test adds to the joined video's frame times (frame number → seconds): joined parts that differ cannot be made on demand.</summary>
    internal Func<int, double>? JoinedTimesShift { get; init; }

    /// <summary>Gets what a test adds to the first picture found by decoding from further back (part number → seconds).</summary>
    internal Func<int, double>? FirstPictureProbeShift { get; init; }

    /// <summary>Gets how long a part runs before its share of the processor is measured (x265 starts slowly; shorter in tests).</summary>
    internal TimeSpan MeasureAfter { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Gets how long the share of the processor is measured (shorter in tests).</summary>
    internal TimeSpan MeasureFor { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Gets the oldest FFmpeg major version an encode runs with (the tests run on whatever FFmpeg the PC has).</summary>
    internal int MinimumFfmpegMajor { get; init; } = FfmpegVersionPolicy.MinimumMajorForEncoding;

    /// <summary>Returns the parts of a plan by its nominal frame rate (the preview), or <see langword="null"/> when it runs in one piece.</summary>
    /// <param name="plan">The plan.</param>
    /// <returns>The parts.</returns>
    internal IReadOnlyList<EncodePart>? PartsOf(TranscodePlan plan) =>
        PartPolicy.OnePieceReason(plan) is null && plan.Source.Timing is { } timing && PartPolicy.EstimateFrames(plan.Source) is { } frames
            ? PartPolicy.Split(frames, timing.FramesPerSecond, PartLength)
            : null;

    private static string PartFileName(int number) => string.Create(CultureInfo.InvariantCulture, $"part-{number:0000}.mkv");

    private static TranscodePaths Paths(TranscodePlan plan, TranscodeTargets targets) =>
        new(plan.Source.Path, targets.PartialPath, plan.IsTwoPass ? Path.Combine(targets.WorkFolder, "x265-stats.log") : null,
            plan.Hdr.Mode == HdrMode.KeepHdr10Plus ? Hdr10PlusJson : null);

    private static string[] ScanArguments(string path) =>
        ["-v", "error", "-show_entries", "packet=stream_index,pts_time,duration_time", "-of", "csv=p=0", path];

    private async Task<TranscodeRunOutcome> RunAsync(TranscodePlan plan, TranscodeTargets targets, IProgress<TranscodeProgress> progress, Run run, CancellationToken cancellationToken)
    {
        var started = Stopwatch.StartNew();
        var commands = new List<string>();
        var notes = new List<string>();
        double averageFps = 0;
        var keepWorkFolder = false;
        using var log = TranscodeLog.Open(fileSystem, targets.LogPath, logger);
        log.Section($"Encode of {plan.Source.Path}");
        log.Step(plan.Settings.CopyVideo
            ? $"Output {targets.OutputPath} · the video copied unchanged · HDR {plan.Hdr.Mode}"
            : $"Output {targets.OutputPath} · {plan.Settings.Encoder} {plan.Settings.RateControl} {plan.Settings.Quality.ToString(CultureInfo.InvariantCulture)} · preset {plan.Settings.Preset} · HDR {plan.Hdr.Mode}");
        try
        {
            var ffmpeg = ffmpegLocator.FindFfmpeg() ?? throw new TranscodeStepException("ffmpeg.exe was not found (PATH or Settings → Media tools).");
            var ffmpegVersion = (await tools.FindWithVersionAsync(HelperTool.Ffmpeg, cancellationToken).ConfigureAwait(false)).Version;
            log.Step($"FFmpeg {ffmpegVersion ?? "(version not reported)"} — {ffmpeg}");
            if (FfmpegVersionPolicy.IsTooOldForEncoding(ffmpegVersion, MinimumFfmpegMajor))
            {
                throw new TranscodeStepException(string.Create(CultureInfo.InvariantCulture,
                    $"FFmpeg {ffmpegVersion} is too old to encode with: encodes need FFmpeg {MinimumFfmpegMajor} or newer (FFmpeg 8 plays the AAC sound of an MP4 film about 43 ms late in the encode). Download it in Settings → Media tools."));
            }

            var mkvmerge = tools.Find(HelperTool.MkvToolNix).Path
                ?? throw new TranscodeStepException("mkvmerge (MKVToolNix) is missing — it puts the encode together; download it in Settings → Media tools.");
            if (File.Exists(targets.OutputPath))
            {
                throw new TranscodeStepException($"The output already exists: {targets.OutputPath} — it is never overwritten.");
            }

            fileSystem.CreateDirectory(targets.WorkFolder);
            fileSystem.PrepareExternalOutput(targets.PartialPath);
            fileSystem.DeleteFileIfExists(targets.PartialPath); // the app's own unfinished output of an earlier attempt
            var context = new RunContext(ffmpeg, mkvmerge, plan, targets, Paths(plan, targets), run, log, progress, commands, notes);
            keepWorkFolder = true; // every finished stage is reused by the next attempt

            if (plan.Hdr.Mode == HdrMode.KeepHdr10Plus)
            {
                var tool = tools.Find(HelperTool.Hdr10PlusTool).Path ?? throw new TranscodeStepException("hdr10plus_tool is missing — download it in Settings → Media tools.");
                await RunToolAsync(context, tool, ["extract", plan.Source.Path, "-o", Hdr10PlusJson], EncodeStep.ReadHdr10Plus, "Reading the HDR10+ metadata", cancellationToken, reads: plan.Source.Path).ConfigureAwait(false);
                if (!File.Exists(Path.Combine(targets.WorkFolder, Hdr10PlusJson)))
                {
                    throw new TranscodeStepException("hdr10plus_tool found no HDR10+ metadata in the source.");
                }
            }

            if (plan.Hdr.Mode == HdrMode.ConvertDolbyVisionProfile7)
            {
                await ExtractProfile7RpuAsync(context, cancellationToken).ConfigureAwait(false);
            }

            var scan = await ScanSourceAsync(context, cancellationToken).ConfigureAwait(false);
            var stages = ReadJson<StageManifest>(Path.Combine(targets.WorkFolder, StagesFile)) is { Version: ManifestVersion } kept ? kept : new StageManifest(ManifestVersion, null, null, null);
            stages = await PrepareTracksAsync(context, scan, TrackKind.Audio, stages, cancellationToken).ConfigureAwait(false);
            stages = await PrepareTracksAsync(context, scan, TrackKind.Subtitle, stages, cancellationToken).ConfigureAwait(false);
            stages = await PrepareGoProAsync(context, scan, stages, cancellationToken).ConfigureAwait(false);
            averageFps = await EncodeVideoAsync(context, scan, stages, cancellationToken).ConfigureAwait(false);

            var video = VideoFile;
            var rawVideo = false;
            string? timestamps = null;
            if (plan.Hdr.Mode == HdrMode.ConvertDolbyVisionProfile7)
            {
                (video, timestamps) = await InjectProfile7RpuAsync(context, cancellationToken).ConfigureAwait(false);
                rawVideo = true;
            }

            await MuxAsync(context, video, rawVideo, timestamps, cancellationToken).ConfigureAwait(false);
            await CheckFinishedTimesAsync(context, scan, cancellationToken).ConfigureAwait(false);
            fileSystem.MoveOwnFile(targets.PartialPath, targets.OutputPath);
            keepWorkFolder = false;
            log.Step($"Finished in {started.Elapsed:hh\\:mm\\:ss} → {targets.OutputPath}");
            logger.LogInformation("Encoded {Source} → {Output} in {Elapsed} ({Fps:0.0} fps)", plan.Source.Path, targets.OutputPath, started.Elapsed, averageFps);
            return new TranscodeRunOutcome(true, null, string.Join(Environment.NewLine, commands), averageFps, started.Elapsed, notes) { NotVerified = [.. context.NotVerified] };
        }
        catch (OperationCanceledException)
        {
            CleanUp(targets);
            log.Step(keepWorkFolder ? "Stopped — the finished stages and parts are kept; the encode continues from them next time." : "Stopped.");
            logger.LogInformation("Encode of {Source} stopped after {Elapsed}", plan.Source.Path, started.Elapsed);
            return new TranscodeRunOutcome(false, "Cancelled.", string.Join(Environment.NewLine, commands), averageFps, started.Elapsed, notes);
        }
        catch (Exception ex) when (ex is TranscodeStepException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or JsonException)
        {
            CleanUp(targets);
            log.Step("FAILED: " + ex.Message);
            logger.LogWarning(ex, "Encode of {Source} failed", plan.Source.Path);
            return new TranscodeRunOutcome(false, ex.Message, string.Join(Environment.NewLine, commands), averageFps, started.Elapsed, notes);
        }
        finally
        {
            if (!keepWorkFolder)
            {
                DiscardProgress(targets.WorkFolder); // the app's own temporary files (stages, parts, stats, RPU, HDR10+ JSON)
            }
        }
    }

    /// <summary>Stage 0: one read of the source — every stream's packets and the video's frame times (kept for the next attempt).</summary>
    private async Task<SourceScan> ScanSourceAsync(RunContext context, CancellationToken cancellationToken)
    {
        var plan = context.Plan;
        var work = context.Targets.WorkFolder;
        var source = new FileInfo(plan.Source.Path);
        var file = Path.Combine(work, ScanFile);
        if (ReadJson<SourceScan>(file) is { Version: ScanVersion } kept && kept.SourceBytes == source.Length && kept.SourceWriteTicks == source.LastWriteTimeUtc.Ticks)
        {
            context.Log.Step(string.Create(CultureInfo.InvariantCulture, $"The source was read by an earlier attempt: {kept.VideoTimes.Count:N0} video frames, {kept.Streams.Count} streams."));
            context.Progress.Report(new TranscodeProgress(1, 1, "Reading the source — kept from an earlier attempt", 0, 0, TimeSpan.Zero, 0)
            {
                Step = EncodeStep.ReadSource,
                StepState = EncodeStepState.Kept,
                StepNote = LogRhythm(context, kept),
            });
            return kept;
        }

        var ffprobe = ffmpegLocator.FindFfprobe() ?? throw new TranscodeStepException("ffprobe.exe was not found.");
        context.Log.Section("Reading the source: every stream's packets and the video's frame times");
        var arguments = ScanArguments(plan.Source.Path);
        context.Commands.Add(CommandLine(ffprobe, arguments));
        var collector = new PacketCollector(plan.Source.Timing?.FileStartSeconds ?? 0, plan.Source.VideoIndex);
        var watch = Stopwatch.StartNew();
        await RunCollectorAsync(context, ffprobe, arguments, collector, EncodeStep.ReadSource, "Reading the source (every frame's time)", cancellationToken).ConfigureAwait(false);

        var scan = collector.ToScan(source.Length, source.LastWriteTimeUtc.Ticks);
        await fileSystem.WriteAllTextAtomicAsync(file, JsonSerializer.Serialize(scan, CompactJson), CancellationToken.None).ConfigureAwait(false);
        var summary = string.Create(CultureInfo.InvariantCulture,
            $"Read in {watch.Elapsed.TotalSeconds:0} s: {scan.VideoTimes.Count:N0} video frames, {scan.Streams.Count} streams ({string.Join(", ", scan.Streams.Select(s => string.Create(CultureInfo.InvariantCulture, $"#{s.Index} {s.Packets:N0} packets")))}).");
        if (plan.Source.Timing is { FramesPerSecond: > 0 } timing && Gaps(scan.VideoTimes, timing.FramesPerSecond) is { Count: > 0 } gaps)
        {
            summary += string.Create(CultureInfo.InvariantCulture,
                $" The video has {gaps.Count} gap(s) longer than a frame (first after frame {gaps[0].Frame:N0}: {gaps[0].Milliseconds:0} ms) — the parts follow the real frame times.");
        }

        if (!scan.HasVideoTimes)
        {
            summary += " Not every video packet has a time.";
        }

        context.Log.Step(summary);
        if (LogRhythm(context, scan) is { } note)
        {
            context.Progress.Report(new TranscodeProgress(1, 1, "Reading the source (every frame's time)", 0, 0, TimeSpan.Zero, 0) { Step = EncodeStep.ReadSource, StepNote = note });
        }

        return scan;
    }

    /// <summary>
    /// Logs how the source's frames follow its frame rate (the encode log and the app's log): a source off its rhythm — a disc joined
    /// from two pieces — is where an encoder on its own clock would move frames by a few milliseconds. Returns the checklist's note.
    /// </summary>
    private string? LogRhythm(RunContext context, SourceScan scan)
    {
        if (!scan.HasVideoTimes || context.Plan.Source.Timing is not { FramesPerSecond: > 0 } timing ||
            EncodeStagePolicy.Rhythm(scan.VideoTimes, timing.FramesPerSecond) is not { } rhythm)
        {
            return null;
        }

        context.Log.Step(string.Create(CultureInfo.InvariantCulture,
            $"Frame rhythm ({timing.RateNumerator}/{timing.RateDenominator}): {rhythm.Describe(timing.FramesPerSecond)}; first frame at {scan.VideoTimes[0]:0.000} s, last at {scan.VideoTimes[^1]:0.000} s."));
        if (!rhythm.OnRhythm)
        {
            logger.LogInformation("Encode of {Source}: the source's frames are off their rhythm — {Rhythm}; the encode keeps their own times",
                context.Plan.Source.Path, rhythm.Describe(timing.FramesPerSecond));
        }

        return rhythm.Note();
    }

    /// <summary>Stages 1 and 2: every kept audio or subtitle track into its own file, each compared with its source track.</summary>
    private async Task<StageManifest> PrepareTracksAsync(RunContext context, SourceScan scan, TrackKind kind, StageManifest stages, CancellationToken cancellationToken)
    {
        var plan = context.Plan;
        var work = context.Targets.WorkFolder;
        var audio = kind == TrackKind.Audio;
        var name = audio ? "audio" : "subtitle";
        var step = audio ? EncodeStep.Audio : EncodeStep.Subtitles;
        var stage = audio ? "Preparing the audio tracks" : "Preparing the subtitle tracks";
        var files = plan.Tracks.Kept.Where(track => track.Track.Kind == kind).Select(TrackFile.For).ToList();
        if (files.Count == 0)
        {
            context.Log.Step($"No {name} tracks to prepare.");
            ReportStep(context, step, stage + " — none kept", EncodeStepState.Skipped, EncodeSkipReason.NoTrack);
            return stages;
        }

        var arguments = FfmpegTranscodeCommandBuilder.BuildTracks(plan, files);
        var fingerprint = Hash(arguments.Append(SourceIdentity(plan)));
        if ((audio ? stages.Audio : stages.Subtitles) == fingerprint && files.All(file => File.Exists(Path.Combine(work, file.FileName))))
        {
            context.Log.Step($"The {files.Count} {name} track(s) were prepared by an earlier attempt.");
            ReportStep(context, step, stage + " — kept from an earlier attempt", EncodeStepState.Kept);
            return stages;
        }

        foreach (var file in files)
        {
            fileSystem.DeleteFileIfExists(Path.Combine(work, file.FileName));
        }

        context.Log.Section(audio ? $"Audio — {files.Count} track(s), each into its own file" : $"Subtitles — {files.Count} track(s), each into its own file");
        ReportStep(context, step, stage);
        // Both read the whole source; a subtitle track's own time moves only with its few pictures.
        await RunFfmpegAsync(context, arguments, block => new TranscodeProgress(1, 1, stage, 0, 0, block.OutTime, block.TotalSize) { Step = step }, cancellationToken,
                reads: plan.Source.Path)
            .ConfigureAwait(false);

        foreach (var file in files)
        {
            var track = file.Plan.Track;
            var source = scan.Streams.FirstOrDefault(stream => stream.Index == track.Index) ?? new StreamTimes(track.Index, 0, 0, 0);
            if (source.Packets == 0)
            {
                // An empty track (some releases carry an empty "forced" subtitle track): FFmpeg writes a file FFprobe cannot read,
                // mkvmerge takes it as an empty track — nothing to compare.
                context.Log.Step($"{file.FileName}: the source track #{track.Index} is empty — kept empty.");
                continue;
            }

            var prepared = await ReadStreamAsync(context, Path.Combine(work, file.FileName), track.Index, step, cancellationToken).ConfigureAwait(false);
            var problem = EncodeStagePolicy.CompareTrack(source, prepared, copied: file.Plan.Action == TrackAction.Copy);
            var label = $"{name} #{track.Index} {track.LanguageKey} {track.Codec}{(file.Plan.Action == TrackAction.Convert ? $" → {file.Plan.Codec}" : string.Empty)}";
            context.Log.Step(string.Create(CultureInfo.InvariantCulture,
                $"{file.FileName}: {label}, {prepared.Packets:N0} packets {prepared.First:0.000}–{prepared.End:0.000} s (source {source.Packets:N0} packets {source.First:0.000}–{source.End:0.000} s) — {problem ?? "OK"}"));
            if (problem is not null)
            {
                throw new TranscodeStepException($"The prepared {label}: {problem}.");
            }
        }

        stages = audio ? stages with { Audio = fingerprint } : stages with { Subtitles = fingerprint };
        await WriteJsonAsync(Path.Combine(work, StagesFile), stages).ConfigureAwait(false);
        return stages;
    }

    /// <summary>
    /// Stage 2b — a GoPro clip only: its telemetry and timecode copied into <c>telemetry.mov</c> (the attachment), the telemetry
    /// compared packet by packet with the source's, and the global tags (recording date, camera) written for mkvmerge.
    /// </summary>
    private async Task<StageManifest> PrepareGoProAsync(RunContext context, SourceScan scan, StageManifest stages, CancellationToken cancellationToken)
    {
        if (context.Plan.GoPro is not { } goPro)
        {
            return stages;
        }

        var work = context.Targets.WorkFolder;
        await fileSystem.WriteAllTextAtomicAsync(Path.Combine(work, MkvMergeCommandBuilder.TagsFile), MkvMergeCommandBuilder.TagsXml(goPro), CancellationToken.None).ConfigureAwait(false);
        context.Log.Step($"GoPro: recording date {goPro.Date?.TagValue ?? "unknown"} ({goPro.Date?.Source.ToString() ?? "-"}); tags {string.Join("; ", goPro.Tags.Select(tag => $"{tag.Key}={tag.Value}"))}");
        if (goPro.HasHiLights)
        {
            await fileSystem.WriteAllTextAtomicAsync(Path.Combine(work, MkvMergeCommandBuilder.ChaptersFile), MkvMergeCommandBuilder.ChaptersXml(goPro), CancellationToken.None).ConfigureAwait(false);
            context.Log.Step(string.Create(CultureInfo.InvariantCulture,
                $"GoPro: {goPro.HiLights!.Count} HiLight mark(s) as chapters ({MkvMergeCommandBuilder.ChaptersFile}): {string.Join(", ", goPro.HiLights.Select(start => $"{start.TotalSeconds:0.000} s"))}"));
        }

        var telemetry = Path.Combine(work, MkvMergeCommandBuilder.TelemetryFile);
        var arguments = FfmpegTranscodeCommandBuilder.BuildTelemetry(context.Plan, MkvMergeCommandBuilder.TelemetryFile);
        var fingerprint = Hash(arguments.Append(SourceIdentity(context.Plan)));
        if (stages.Telemetry == fingerprint && File.Exists(telemetry))
        {
            context.Log.Step("The GoPro telemetry was kept by an earlier attempt.");
            ReportStep(context, EncodeStep.GoProTelemetry, "Keeping the GoPro telemetry — kept from an earlier attempt", EncodeStepState.Kept);
            return stages;
        }

        fileSystem.DeleteFileIfExists(telemetry);
        context.Log.Section("GoPro telemetry and timecode — into their own file (the attachment)");
        ReportStep(context, EncodeStep.GoProTelemetry, "Keeping the GoPro telemetry");
        await RunFfmpegAsync(context, arguments, block => new TranscodeProgress(1, 1, "Keeping the GoPro telemetry", 0, 0, block.OutTime, block.TotalSize) { Step = EncodeStep.GoProTelemetry },
                cancellationToken)
            .ConfigureAwait(false);
        var source = scan.Streams.FirstOrDefault(stream => stream.Index == goPro.TelemetryIndex) ?? new StreamTimes(goPro.TelemetryIndex, 0, 0, 0);
        var kept = await ReadStreamAsync(context, telemetry, goPro.TelemetryIndex, EncodeStep.GoProTelemetry, cancellationToken).ConfigureAwait(false);
        var problem = EncodeStagePolicy.CompareTrack(source, kept, copied: true);
        context.Log.Step(string.Create(CultureInfo.InvariantCulture,
            $"{MkvMergeCommandBuilder.TelemetryFile}: {new FileInfo(telemetry).Length / 1024.0:0} KB, telemetry {kept.Packets:N0} packets {kept.First:0.000}–{kept.End:0.000} s (source {source.Packets:N0} packets {source.First:0.000}–{source.End:0.000} s) — {problem ?? "OK"}"));
        if (problem is not null)
        {
            throw new TranscodeStepException($"The kept GoPro telemetry: {problem}.");
        }

        stages = stages with { Telemetry = fingerprint };
        await WriteJsonAsync(Path.Combine(work, StagesFile), stages).ConfigureAwait(false);
        return stages;
    }

    /// <summary>Stage 3: the video — in parts on the real frame times or in one piece — compared with the source's frame times.</summary>
    private async Task<double> EncodeVideoAsync(RunContext context, SourceScan scan, StageManifest stages, CancellationToken cancellationToken)
    {
        var plan = context.Plan;
        var work = context.Targets.WorkFolder;
        var video = Path.Combine(work, VideoFile);
        var parts = PartsOf(plan);
        var again = false;
        if (parts is not null && ReadManifest(work) is { OnePiece: true })
        {
            context.Log.Step("An earlier attempt found that this source cannot be cut frame-exactly — it is encoded in one piece.");
            parts = null;
            again = true;
        }
        else if (parts is null)
        {
            context.Log.Step($"Video in one piece: {PartPolicy.OnePieceReason(plan)}.");
        }

        if (parts is not null && !scan.HasVideoTimes)
        {
            // An AVI with B-frames: the seek lands 1–4 frames before the part's frame, by an amount that changes along the film.
            context.Log.Step("Video in one piece: not every video packet has a time, so the film cannot be cut on exact frames.");
            parts = null;
        }

        if (parts is not null && plan.Source.Timing is { } timing)
        {
            parts = PartPolicy.Place(PartPolicy.Split(scan.VideoTimes.Count, timing.FramesPerSecond, PartLength), scan.VideoTimes);
        }

        var fingerprint = parts is not null ? Fingerprint(plan, parts) : OnePieceFingerprint(plan, context.Paths);
        if (stages.Video == fingerprint && File.Exists(video))
        {
            context.Log.Step("The video was encoded and checked by an earlier attempt.");
            foreach (var step in parts is not null ? [EncodeStep.VideoInParts, EncodeStep.JoinParts] : OnePieceSteps(plan, again))
            {
                ReportStep(context, step, "The video — kept from an earlier attempt", EncodeStepState.Kept);
            }

            if (stages.VideoProblem is { } earlier)
            {
                // The joined parts of an earlier attempt did not pass: the film is still finished from them, still not verified.
                context.NotVerified.Add(earlier);
                context.Log.Step($"{earlier} — found by the earlier attempt; the film is finished from its parts and marked NOT VERIFIED.");
            }

            return 0;
        }

        fileSystem.DeleteFileIfExists(video);
        double fps = 0;
        string? problem = null;
        var total = scan.HasVideoTimes ? scan.VideoTimes.Count : PartPolicy.EstimateFrames(plan.Source) ?? 0;
        if (parts is not null)
        {
            try
            {
                (fps, problem) = await EncodeInPartsAsync(context, parts, scan, cancellationToken).ConfigureAwait(false);
            }
            catch (PartMismatchException ex)
            {
                // Correctness first: a source that cannot be cut frame-exactly is encoded in one piece (and stays so).
                context.Log.Step($"{ex.Message} — the parts are discarded and the film is encoded in one piece.");
                context.Notes.Add(ex.Message + " — encoded in one piece instead.");
                DeleteParts(work);
                fileSystem.DeleteFileIfExists(video);
                await WriteManifestAsync(work, new PartsManifest(ManifestVersion, string.Empty, 0, 0, [], OnePiece: true)).ConfigureAwait(false);
                parts = null;
                again = true;
                fingerprint = OnePieceFingerprint(plan, context.Paths);
                context.Progress.Report(new TranscodeProgress(1, 1, AgainInOnePieceStage, 0, 0, TimeSpan.Zero, 0)
                {
                    Step = EncodeStep.VideoAgainInOnePiece,
                    VideoDiscarded = true,
                    StepNote = ex.Message,
                    TotalFrames = total,
                });
            }
        }

        if (parts is null)
        {
            fps = await EncodeInOnePieceAsync(context, again, total, cancellationToken).ConfigureAwait(false);
            if (await CheckVideoAsync(context, scan, OnePieceSteps(plan, again)[^1], cancellationToken).ConfigureAwait(false) is { Passed: false } check)
            {
                context.Notes.Add($"The encoded video differs from the source: {check.Problem}.");
            }
        }
        else
        {
            // The joined video is checked; the parts are no longer needed (the video is the kept stage now).
            foreach (var file in Directory.EnumerateFiles(work, "part-*.mkv"))
            {
                fileSystem.DeleteFileIfExists(file);
            }
        }

        await WriteJsonAsync(Path.Combine(work, StagesFile), stages with { Video = fingerprint, VideoProblem = problem }).ConfigureAwait(false);
        return fps;
    }

    /// <summary>
    /// Encodes the video in one piece — or again in one piece after the parts were discarded, or in two passes, or copied — each pass
    /// reported as its own step; a single pass reports its frames of the film's (the monitor's "n of m frames").
    /// </summary>
    private async Task<double> EncodeInOnePieceAsync(RunContext context, bool again, long totalFrames, CancellationToken cancellationToken)
    {
        var plan = context.Plan;
        var paths = context.Paths with { OutputPath = VideoFile };
        var passes = plan.IsTwoPass ? 2 : 1;
        var steps = OnePieceSteps(plan, again);
        var frames = 0L;
        var encodeTime = TimeSpan.Zero;
        for (var pass = 1; pass <= passes; pass++)
        {
            var kind = passes == 1 ? TranscodePass.Single : pass == 1 ? TranscodePass.First : TranscodePass.Second;
            var step = steps[pass - 1];
            var stage = step switch
            {
                EncodeStep.VideoCopy => "Copying the video unchanged",
                EncodeStep.VideoPass1 => "Analysing the video (pass 1 of 2)",
                EncodeStep.VideoPass2 => "Encoding the video (pass 2 of 2)",
                EncodeStep.VideoAgainInOnePiece => AgainInOnePieceStage,
                _ => "Encoding the video in one piece",
            };
            var arguments = FfmpegTranscodeCommandBuilder.Build(plan, paths, kind, film: true);
            context.Log.Section(step switch
            {
                EncodeStep.VideoCopy => "Video copied unchanged",
                EncodeStep.VideoAgainInOnePiece => "Video again in one piece",
                EncodeStep.VideoInOnePiece => "Video in one piece",
                _ => $"Video, pass {pass} of 2",
            });
            ReportStep(context, step, stage);
            var watch = Stopwatch.StartNew();
            var pausedBefore = context.Run.Paused;
            var current = pass;
            var counted = passes == 1 && !plan.Settings.CopyVideo ? totalFrames : 0;
            frames = await RunFfmpegAsync(context, arguments, block =>
                new TranscodeProgress(current, passes, stage, block.Frame, block.Fps, block.OutTime, block.TotalSize)
                {
                    Step = step,
                    FramesDone = counted > 0 ? block.Frame : 0,
                    TotalFrames = counted,
                    Quantizer = block.Quantizer,
                    BitrateKbps = block.BitrateKbps,
                    Speed = block.Speed,
                }, cancellationToken).ConfigureAwait(false);
            encodeTime += watch.Elapsed - (context.Run.Paused - pausedBefore);
        }

        return encodeTime > TimeSpan.Zero ? frames * (double)passes / encodeTime.TotalSeconds : 0;
    }

    /// <summary>The checklist's steps of a video in one piece: copied, two passes, again in one piece (the parts discarded) or in one piece.</summary>
    /// <param name="plan">The plan.</param>
    /// <param name="again">Whether the parts of this film were discarded (now or by an earlier attempt).</param>
    /// <returns>One step per pass.</returns>
    internal static EncodeStep[] OnePieceSteps(TranscodePlan plan, bool again) =>
        plan.Settings.CopyVideo ? [EncodeStep.VideoCopy]
        : plan.IsTwoPass ? [EncodeStep.VideoPass1, EncodeStep.VideoPass2]
        : again ? [EncodeStep.VideoAgainInOnePiece]
        : [EncodeStep.VideoInOnePiece];

    /// <summary>Reports that a step runs, was kept from an earlier attempt or is skipped (the checklist of <em>Encode details</em>).</summary>
    private static void ReportStep(RunContext context, EncodeStep step, string stage, EncodeStepState state = EncodeStepState.Running,
        EncodeSkipReason skip = EncodeSkipReason.None) =>
        context.Progress.Report(new TranscodeProgress(1, 1, stage, 0, 0, TimeSpan.Zero, 0) { Step = step, StepState = state, SkipReason = skip });

    /// <summary>
    /// Encodes the video in parts, joins them and checks every frame's time; joined parts that do not pass are kept (the film is finished
    /// from them) and the reason returned.
    /// </summary>
    private async Task<(double Fps, string? Problem)> EncodeInPartsAsync(RunContext context, IReadOnlyList<EncodePart> parts, SourceScan scan, CancellationToken cancellationToken)
    {
        var plan = context.Plan;
        var work = context.Targets.WorkFolder;
        var timing = plan.Source.Timing!;
        var total = scan.HasVideoTimes ? scan.VideoTimes.Count : PartPolicy.EstimateFrames(plan.Source)!.Value;
        var fingerprint = Fingerprint(plan, parts);
        var manifest = ReadManifest(work);
        if (manifest is not null && manifest.Fingerprint != fingerprint)
        {
            context.Log.Step($"The settings or the source changed since the last attempt — the {manifest.Finished.Count} finished part(s) are not used.");
            DeleteParts(work);
            manifest = null;
        }

        manifest ??= new PartsManifest(ManifestVersion, fingerprint, total, parts.Count, [], OnePiece: false);
        manifest.Finished.RemoveAll(part => !File.Exists(Path.Combine(work, PartFileName(part.Number))));
        RemoveUnfinishedParts(work, manifest);
        if (manifest.Finished.Count > 0)
        {
            var done = manifest.Finished.Sum(part => part.Frames);
            context.Log.Step(string.Create(CultureInfo.InvariantCulture,
                $"Continuing: {manifest.Finished.Count} of {parts.Count} parts were finished earlier ({100.0 * done / total:0.0} % of the film)."));
        }
        else
        {
            context.Log.Step(string.Create(CultureInfo.InvariantCulture, $"Video in {parts.Count} part(s) of {PartLength.TotalMinutes:0.#} min ({total} frames); finished parts are kept if the encode stops."));
        }

        context.Progress.Report(new TranscodeProgress(1, 1, "Encoding the video in parts", 0, 0, TimeSpan.Zero, 0) { Step = EncodeStep.VideoInParts, Parts = parts.Count });
        using var tracker = new PartsTracker(context.Progress, context.Run, parts, total, manifest);
        var waiting = new Queue<EncodePart>(parts.Where(part => manifest.Finished.All(finished => finished.Number != part.Number)));
        var chosen = settings.Current.Encode?.PartsAtOnce ?? 0;
        var atOnce = Math.Max(1, chosen);
        if (waiting.Count > 1)
        {
            context.Log.Step(chosen switch
            {
                0 => "Parts at once: decided after measuring how much of the processor the first part uses (Settings → Encode).",
                1 => "Parts at once: one after the other (Settings → Encode).",
                _ => string.Create(CultureInfo.InvariantCulture, $"Parts at once: {chosen} (Settings → Encode)."),
            });
        }

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var measuring = chosen == 0 && waiting.Count > 1 ? MeasurePartsAtOnceAsync(context, stop.Token) : null;
        var running = new List<Task>();
        Exception? failure = null;
        try
        {
            while (true)
            {
                while (failure is null && running.Count < atOnce && waiting.Count > 0)
                {
                    running.Add(EncodePartAsync(context, waiting.Dequeue(), scan, tracker, stop.Token));
                }

                if (running.Count == 0)
                {
                    break;
                }

                var ended = await Task.WhenAny(measuring is null ? running : running.Append(measuring)).ConfigureAwait(false);
                if (ended == measuring)
                {
                    atOnce = measuring.IsCompletedSuccessfully ? Math.Max(atOnce, measuring.Result) : atOnce;
                    measuring = null;
                    continue;
                }

                running.Remove(ended);
                if (!ended.IsCompletedSuccessfully && failure is null)
                {
                    // The first failure stops the parts running beside it (each removes its unfinished file); the finished ones stay.
                    failure = ended.IsCanceled ? new OperationCanceledException(cancellationToken) : ended.Exception!.InnerException ?? ended.Exception;
                    await stop.CancelAsync().ConfigureAwait(false);
                }
            }
        }
        finally
        {
            if (measuring is not null)
            {
                await stop.CancelAsync().ConfigureAwait(false);
                try
                {
                    await measuring.ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // Every part ended before the measurement did.
                }
            }
        }

        if (failure is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
        }

        // Join the parts (copied): each one placed where the next part's first frame is in the source.
        var byNumber = parts.ToDictionary(part => part.Number);
        var ordered = manifest.Finished.OrderBy(part => part.Number).ToList();
        var videoSeconds = manifest.EncodeSeconds();
        context.Log.Step(string.Create(CultureInfo.InvariantCulture,
            $"All {ordered.Count} parts encoded: {ordered.Sum(part => part.Frames):N0} frames in {TimeSpan.FromSeconds(videoSeconds):hh\\:mm\\:ss} of clock time ({(videoSeconds > 0 ? ordered.Sum(part => part.Frames) / videoSeconds : 0):0.0} fps; the parts' own times add up to {TimeSpan.FromSeconds(ordered.Sum(part => part.Seconds)):hh\\:mm\\:ss})."));
        await fileSystem.WriteAllTextAtomicAsync(Path.Combine(work, ConcatFile),
            FfmpegTranscodeCommandBuilder.ConcatList(ordered.Select(part => (PartFileName(part.Number), byNumber[part.Number].Duration ?? timing.SecondsOf(part.Frames)))),
            CancellationToken.None).ConfigureAwait(false);
        context.Log.Section("Joining the video parts");
        var join = FfmpegTranscodeCommandBuilder.BuildVideoJoin(plan, ConcatFile, VideoFile, scan.HasVideoTimes ? scan.VideoTimes[0] : null);
        ReportStep(context, EncodeStep.JoinParts, "Joining the video parts");
        await RunFfmpegAsync(context, join, block => new TranscodeProgress(1, 1, "Joining the video parts", block.Frame, block.Fps, block.OutTime, block.TotalSize)
        {
            Step = EncodeStep.JoinParts,
            Part = parts.Count,
            Parts = parts.Count,
            FramesDone = total,
            TotalFrames = total,
            Speed = block.Speed,
        }, cancellationToken).ConfigureAwait(false);

        string? problem = null;
        if (await CheckVideoAsync(context, scan, EncodeStep.JoinParts, cancellationToken).ConfigureAwait(false) is { Passed: false } check)
        {
            // Every frame once and nearer its own time than its neighbour's: the encoder's rounding, which the film in one piece would
            // have the same way (measured) — hours of parts are not thrown away for it.
            var frame = context.Plan.Source.Timing is { FramesPerSecond: > 0 } clock ? 1 / clock.FramesPerSecond : 0;
            if (check.KeepsEveryFrameInItsPlace(frame))
            {
                var note = string.Create(CultureInfo.InvariantCulture,
                    $"The video's frame times differ from the source's by up to {check.MaxDifferenceSeconds * 1000:0} ms — less than half a frame, every frame once in its place: {check.Problem}");
                context.Log.Step(note + " — the parts are kept.");
                context.Notes.Add(note + ".");
                context.Progress.Report(new TranscodeProgress(1, 1, "Checking every frame's time in the joined video", 0, 0, TimeSpan.Zero, 0)
                {
                    Step = EncodeStep.JoinParts,
                    StepNote = string.Create(CultureInfo.InvariantCulture, $"every frame in its place, up to {check.MaxDifferenceSeconds * 1000:0} ms from the source's time — the parts are kept"),
                });
            }
            else
            {
                // Hours of parts are never thrown away by the app (2026-11-24): the film is finished from them and marked NOT VERIFIED
                // with the reason — the user compares it, keeps it, or encodes the film again in one piece.
                problem = $"The joined video differs from the source: {check.Problem}";
                context.Log.Step(problem + " — the parts are kept: the film is finished from them and its file is marked NOT VERIFIED (keep it, or encode the film again in one piece).");
                context.NotVerified.Add(problem);
                context.Progress.Report(new TranscodeProgress(1, 1, "Checking every frame's time in the joined video — FAILED, the film is finished from its parts", 0, 0, TimeSpan.Zero, 0)
                {
                    Step = EncodeStep.JoinParts,
                    StepState = EncodeStepState.Failed,
                    StepNote = problem,
                });
            }
        }

        var encodeSeconds = manifest.EncodeSeconds();
        return (encodeSeconds > 0 ? ordered.Sum(part => part.Frames) / encodeSeconds : 0, problem);
    }

    /// <summary>Encodes one part, counts its frames and records it as finished (several run at once).</summary>
    private async Task EncodePartAsync(RunContext context, EncodePart part, SourceScan scan, PartsTracker tracker, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var plan = context.Plan;
        var work = context.Targets.WorkFolder;
        var total = tracker.TotalFrames;
        var path = Path.Combine(work, PartFileName(part.Number));
        var last = part.Frames is { } count ? part.StartFrame + count - 1 : total - 1;
        var beside = tracker.RunningParts();
        context.Log.Section(string.Create(CultureInfo.InvariantCulture,
            $"Part {part.Number} of {tracker.Parts} — frames {part.StartFrame}–{(part.IsLast ? "end" : last.ToString(CultureInfo.InvariantCulture))}{beside.Count switch { 0 => string.Empty, 1 => $" (at once with part {beside[0]})", _ => $" (at once with parts {string.Join(", ", beside)})" }}"));
        var startTime = TimeSpan.FromSeconds(scan.HasVideoTimes ? scan.VideoTimes[(int)part.StartFrame] : plan.Source.Timing!.SecondsOf(part.StartFrame));
        var watch = Stopwatch.StartNew();
        var pausedBefore = context.Run.Paused;
        tracker.Start(part.Number, startTime);
        await RunPartOnItsFrameAsync(context, part, scan, path, tracker, cancellationToken).ConfigureAwait(false);

        var seconds = (watch.Elapsed - (context.Run.Paused - pausedBefore)).TotalSeconds;
        var frames = await CountFramesAsync(path, work, cancellationToken).ConfigureAwait(false);
        var expected = part.Frames ?? (scan.HasVideoTimes ? total - part.StartFrame : (long?)null);
        if (frames <= 0 || (expected is { } exact && frames != exact))
        {
            tracker.Stop(part.Number);
            throw new PartMismatchException(string.Create(CultureInfo.InvariantCulture,
                $"Part {part.Number} has {frames} frames instead of {expected?.ToString(CultureInfo.InvariantCulture) ?? "some"}"));
        }

        var bytes = new FileInfo(path).Length;
        var kept = await tracker.FinishAsync(new FinishedPart(part.Number, part.StartFrame, frames, bytes, seconds), json => WriteManifestTextAsync(work, json)).ConfigureAwait(false);
        context.Log.Step(string.Create(CultureInfo.InvariantCulture,
            $"Part {part.Number} done: {frames} frames, {bytes / 1e6:0.0} MB, {seconds:0} s ({(seconds > 0 ? frames / seconds : 0):0.0} fps) — {kept} of {tracker.Parts} parts kept"));
    }

    /// <summary>
    /// Runs a part's FFmpeg and makes sure it starts on its own frame: the key frame a seek lands on is not always
    /// a clean start, FFmpeg then gives no picture up to the next key frame, and the part — moved back to time 0 and cut by its frame count —
    /// would hold later pictures with correct times. Its first picture is read from the log as soon as it comes. When it is not where the
    /// packet times say, the same place is decoded from further back while the encode goes on — packet times can differ without any fault
    /// (an AVI with B-frames: 36 such seeks among the user's films, every one right). A part that really started late stops at once and
    /// starts again, decoded from further back. A part that cannot be placed sends the film to one piece.
    /// </summary>
    private async Task RunPartOnItsFrameAsync(RunContext context, EncodePart part, SourceScan scan, string path, PartsTracker tracker, CancellationToken cancellationToken)
    {
        var plan = context.Plan;
        var timing = plan.Source.Timing!;
        var seek = PartPolicy.SeekSeconds(part, timing);
        var expected = PartPolicy.ExpectedFirstPicture(part, scan.HasVideoTimes ? scan.VideoTimes : null, timing);
        double[] runUps = [0, .. PartPolicy.RunUpSeconds];
        for (var attempt = 0; attempt < runUps.Length; attempt++)
        {
            fileSystem.DeleteFileIfExists(path);
            var arguments = FfmpegTranscodeCommandBuilder.BuildPart(plan, context.Paths with { OutputPath = path }, part, runUps[attempt]);
            var runUp = seek is { } point ? FfmpegTranscodeCommandBuilder.EffectiveRunUp(point, runUps[attempt]) : 0;
            var reading = new FirstPictureReading();
            var tried = attempt;
            using var wrongStart = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            void Read(string line)
            {
                if (seek is not { } from || reading.Seen || FfmpegTranscodeCommandBuilder.ParseFirstPicture(line) is not { } time)
                {
                    return;
                }

                var first = time - runUp + (FirstPictureShift?.Invoke(part.Number, tried) ?? 0);
                reading.Record(first);
                if (!PartPolicy.StartsOnItsFrame(first, expected, timing.FramesPerSecond))
                {
                    reading.Confirming = IsReallyLateAsync(context, part, from, first, reading, wrongStart, cancellationToken);
                }
            }

            try
            {
                await RunFfmpegAsync(context, arguments, block => tracker.Report(part.Number, block), $"part {part.Number}", wrongStart.Token, Read).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or TranscodeStepException)
            {
                if (cancellationToken.IsCancellationRequested || reading.Confirming is not { } confirming || !await confirming.ConfigureAwait(false))
                {
                    tracker.Stop(part.Number);
                    fileSystem.DeleteFileIfExists(path); // the unfinished part (the app's own file); the finished ones stay
                    throw;
                }
            }

            if (reading.Confirming is not { } asked || !await asked.ConfigureAwait(false))
            {
                if (seek is not null && !reading.Seen)
                {
                    context.Log.Step($"Part {part.Number}: FFmpeg did not report its first picture — the check against the original will show whether it is in its place.");
                }

                return;
            }

            fileSystem.DeleteFileIfExists(path);
            var off = reading.Time - (reading.Truth ?? expected);
            var message = string.Create(CultureInfo.InvariantCulture,
                $"Part {part.Number} started {Math.Abs(off):0.00} s ({Math.Abs(off) * timing.FramesPerSecond:0} frames) {(off > 0 ? "late" : "early")}");
            if (attempt + 1 < runUps.Length)
            {
                var next = string.Create(CultureInfo.InvariantCulture, $"{message}: the key frame before it is no clean start — it runs again, decoded from {runUps[attempt + 1]:0} s before its place");
                context.Log.Step(next + ".");
                logger.LogWarning("Encode of {Source}: {Message}", plan.Source.Path, next);
                lock (context.Notes)
                {
                    context.Notes.Add(next + ".");
                }
            }
            else
            {
                tracker.Stop(part.Number);
                throw new PartMismatchException($"{message} even when decoded from further back");
            }
        }
    }

    /// <summary>
    /// Decides whether a first picture that is not where the packet times say is really misplaced: the same seek point is reached by
    /// decoding from further back and cutting by time, which does not depend on the key frame a seek lands on. A late part's run is stopped.
    /// When this cannot be told the part goes on — the comparison of every picture with the original judges it at the end.
    /// </summary>
    private async Task<bool> IsReallyLateAsync(RunContext context, EncodePart part, double seek, double first, FirstPictureReading reading, CancellationTokenSource run, CancellationToken cancellationToken)
    {
        var frameRate = context.Plan.Source.Timing!.FramesPerSecond;
        var back = FfmpegTranscodeCommandBuilder.EffectiveRunUp(seek, PartPolicy.RunUpSeconds[0]);
        try
        {
            var result = await processes.RunAsync(
                new ProcessRequest(context.Ffmpeg, FfmpegTranscodeCommandBuilder.BuildFirstPictureProbe(context.Plan, seek, back), context.Targets.WorkFolder, CountTimeout),
                null,
                cancellationToken).ConfigureAwait(false);
            var time = result.StandardError.Split('\n').Select(FfmpegTranscodeCommandBuilder.ParseFirstPicture).FirstOrDefault(value => value is not null);
            if (time is not { } found)
            {
                context.Log.Step($"Part {part.Number}: its first picture could not be compared with a decode from further back — the check against the original will judge it.");
                return false;
            }

            var truth = found - back + (FirstPictureProbeShift?.Invoke(part.Number) ?? 0);
            reading.Truth = truth;
            if (PartPolicy.StartsOnItsFrame(first, truth, frameRate))
            {
                context.Log.Step(string.Create(CultureInfo.InvariantCulture, $"Part {part.Number}: its first picture is the one a decode from further back gives ({first:0.000} s after the seek; the packet times differ here)."));
                return false;
            }

            await run.CancelAsync().ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false; // the encode was stopped
        }
    }

    /// <summary>
    /// Measures how much of the processor one running part uses once x265 runs steadily and returns how many parts fit at once
    /// (<see cref="PartPolicy.PartsAtOnce"/>). A pause, or the part ending during the measurement, measures again on the next part.
    /// </summary>
    private async Task<int> MeasurePartsAtOnceAsync(RunContext context, CancellationToken cancellationToken)
    {
        while (true)
        {
            await Task.Delay(MeasureAfter, cancellationToken).ConfigureAwait(false);
            var first = context.Run.SampleProcess();
            var paused = context.Run.Paused;
            if (first is not { IsSuspended: false, Count: 1 })
            {
                continue;
            }

            await Task.Delay(MeasureFor, cancellationToken).ConfigureAwait(false);
            var second = context.Run.SampleProcess();
            if (second is not { IsSuspended: false } || !second.CoversSameProcesses(first) || context.Run.Paused != paused)
            {
                continue;
            }

            var seconds = (second.SampledUtc - first.SampledUtc).TotalSeconds;
            var processors = Math.Max(1, second.Processors);
            var busy = seconds > 0 ? (second.CpuTime - first.CpuTime).TotalSeconds / seconds : 0;
            var atOnce = PartPolicy.PartsAtOnce(busy / processors);
            context.Log.Step(string.Create(CultureInfo.InvariantCulture,
                $"Parts at once: one part keeps {busy:0.0} of {processors} logical processors busy ({100 * busy / processors:0} %) — {(atOnce > 1 ? $"{atOnce} parts run at once from now on (⌈1 ÷ share⌉, at most {PartPolicy.MostPartsAtOnce})" : "it keeps the processor busy, one after the other")}."));
            logger.LogInformation("Encode of {Source}: one part uses {Share:0} % of the processor — {AtOnce} part(s) at once", context.Plan.Source.Path, 100 * busy / processors, atOnce);
            return atOnce;
        }
    }

    /// <summary>Compares the encoded video's frame times with the source's (every frame once, at its time).</summary>
    private async Task<TimelineCheck?> CheckVideoAsync(RunContext context, SourceScan scan, EncodeStep step, CancellationToken cancellationToken)
    {
        if (!scan.HasVideoTimes)
        {
            context.Log.Step("The video's frame times were not compared (the source has packets without a time).");
            return null;
        }

        var ffprobe = ffmpegLocator.FindFfprobe() ?? throw new TranscodeStepException("ffprobe.exe was not found.");
        var collector = new PacketCollector(0, 0);
        await RunCollectorAsync(context, ffprobe, ["-v", "error", "-select_streams", "v:0", "-show_entries", "packet=stream_index,pts_time,duration_time", "-of", "csv=p=0", VideoFile],
            collector, step, step == EncodeStep.JoinParts ? "Checking every frame's time in the joined video" : "Checking every frame's time in the video", cancellationToken, logCommand: false)
            .ConfigureAwait(false);
        var times = collector.SortedVideoTimes();
        if (step == EncodeStep.JoinParts && JoinedTimesShift is { } shift)
        {
            times = [.. times.Select((time, index) => time + shift(index))];
        }

        var check = EncodeStagePolicy.CompareTimeline(scan.VideoTimes, times);
        context.Log.Step(check.Passed ? $"Video checked: {check.Describe()}." : $"Video check FAILED: {check.Describe()}.");
        if (check.Passed)
        {
            context.Progress.Report(new TranscodeProgress(1, 1, "Checking every frame's time in the video", 0, 0, TimeSpan.Zero, 0)
            {
                Step = step,
                StepNote = "every frame at the source's time — " + LargestDifference(check),
            });
        }
        else
        {
            logger.LogWarning("Encode of {Source}: the video's frame times differ from the source's — {Check}", context.Plan.Source.Path, check.Describe());
        }

        return check;
    }

    private static string LargestDifference(TimelineCheck check) =>
        string.Create(CultureInfo.InvariantCulture, $"largest difference {check.MaxDifferenceSeconds * 1000:0} ms");

    /// <summary>
    /// Checks every frame's time in the finished file against the source's — the last word on the times after mkvmerge (a raw Dolby
    /// Vision video gets them from a timestamp file). Logged and noted on the step; it does not fail the encode.
    /// </summary>
    private async Task CheckFinishedTimesAsync(RunContext context, SourceScan scan, CancellationToken cancellationToken)
    {
        if (!scan.HasVideoTimes)
        {
            return;
        }

        var ffprobe = ffmpegLocator.FindFfprobe() ?? throw new TranscodeStepException("ffprobe.exe was not found.");
        var collector = new PacketCollector(0, 0);
        await RunCollectorAsync(context, ffprobe,
            ["-v", "error", "-select_streams", "v:0", "-show_entries", "packet=stream_index,pts_time,duration_time", "-of", "csv=p=0", context.Targets.PartialPath],
            collector, EncodeStep.PutTogether, "Checking every frame's time in the finished file", cancellationToken, logCommand: false).ConfigureAwait(false);
        var check = EncodeStagePolicy.CompareTimeline(scan.VideoTimes, collector.SortedVideoTimes());
        context.Log.Step($"Finished file's frame times: {check.Describe()}.");
        context.Progress.Report(new TranscodeProgress(1, 1, "Checking every frame's time in the finished file", 0, 0, TimeSpan.Zero, 0)
        {
            Step = EncodeStep.PutTogether,
            StepNote = check.Passed ? "every frame at the source's time — " + LargestDifference(check) : "frame times: " + check.Describe(),
        });
        if (!check.Passed)
        {
            logger.LogWarning("Encode of {Source}: the finished file's frame times differ from the source's — {Check}", context.Plan.Source.Path, check.Describe());
        }
    }

    /// <summary>Stage 4: mkvmerge puts the video, the prepared tracks and the source's chapters, attachments and tags together.</summary>
    private async Task MuxAsync(RunContext context, string video, bool rawVideo, string? timestamps, CancellationToken cancellationToken)
    {
        var plan = context.Plan;
        var tracks = plan.Tracks.Kept.Select(TrackFile.For).ToList();
        var arguments = MkvMergeCommandBuilder.Build(plan, video, rawVideo, tracks, context.Targets.PartialPath, timestamps);
        var commandLine = CommandLine(context.MkvMerge, arguments);
        context.Commands.Add(commandLine);
        context.Log.Section("Putting the encode together (mkvmerge): the video, the tracks, chapters, attachments and tags");
        context.Log.Command(commandLine);
        const string Stage = "Putting the file together (mkvmerge)";
        ReportStep(context, EncodeStep.PutTogether, Stage);
        var duration = plan.Source.Duration;
        var messages = new List<string>();
        using var process = LongRunningProcess.Start(new LongProcessRequest(context.MkvMerge, arguments, context.Targets.WorkFolder, ProcessorsToUse()), line =>
        {
            if (line.StartsWith("#GUI#progress ", StringComparison.Ordinal))
            {
                if (int.TryParse(line.AsSpan(14).TrimEnd('%'), NumberStyles.Integer, CultureInfo.InvariantCulture, out var percent))
                {
                    context.Progress.Report(new TranscodeProgress(1, 1, Stage, 0, 0, duration * (percent / 100.0), 0) { Step = EncodeStep.PutTogether });
                }

                return;
            }

            context.Log.Output(line);
            if (line.StartsWith("#GUI#warning", StringComparison.Ordinal) || line.StartsWith("#GUI#error", StringComparison.Ordinal) ||
                line.StartsWith("Warning", StringComparison.Ordinal) || line.StartsWith("Error", StringComparison.Ordinal))
            {
                lock (messages)
                {
                    messages.Add(line.Replace("#GUI#", string.Empty, StringComparison.Ordinal).Trim());
                }
            }
        }, logger, context.Log.Output);
        context.Run.Attach(process);
        int exitCode;
        try
        {
            exitCode = await process.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            context.Run.Detach(process);
        }

        context.Log.Step($"mkvmerge exited with code {exitCode}");
        List<string> said;
        lock (messages)
        {
            said = [.. messages];
        }

        // mkvmerge: 0 = done, 1 = done with warnings, 2 = failed.
        if (exitCode >= 2)
        {
            throw new TranscodeStepException($"mkvmerge failed (exit code {exitCode}): {(said.Count > 0 ? string.Join(" | ", said.TakeLast(3)) : LastError(process))}");
        }

        if (exitCode == 1)
        {
            context.Notes.AddRange(said.Take(3).Select(message => "mkvmerge: " + message));
        }

        if (rawVideo && timestamps is not null)
        {
            await SetDefaultDurationAsync(context, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Runs a tool that prints packets and feeds them to a collector (progress from the packet times).</summary>
    private async Task RunCollectorAsync(RunContext context, string tool, IReadOnlyList<string> arguments, PacketCollector collector, EncodeStep step, string stage,
        CancellationToken cancellationToken, bool logCommand = true)
    {
        if (logCommand)
        {
            context.Log.Command(CommandLine(tool, arguments));
        }

        ReportStep(context, step, stage);
        var reported = 0L;
        using var process = LongRunningProcess.Start(new LongProcessRequest(tool, arguments, context.Targets.WorkFolder, null), line =>
        {
            collector.Add(line);
            if (collector.Lines - reported >= 20_000)
            {
                reported = collector.Lines;
                context.Progress.Report(new TranscodeProgress(1, 1, stage, collector.VideoFrames, 0, TimeSpan.FromSeconds(Math.Max(0, collector.LatestTime)), 0) { Step = step });
            }
        }, logger, context.Log.Output);
        context.Run.Attach(process);
        int exitCode;
        try
        {
            exitCode = await process.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            context.Run.Detach(process);
        }

        if (exitCode != 0)
        {
            throw new TranscodeStepException($"{Path.GetFileName(tool)} failed (exit code {exitCode}) — {stage}: {LastError(process)}");
        }
    }

    /// <summary>Reads one prepared track's packets (a file with a single stream).</summary>
    private async Task<StreamTimes> ReadStreamAsync(RunContext context, string path, int sourceIndex, EncodeStep step, CancellationToken cancellationToken)
    {
        var ffprobe = ffmpegLocator.FindFfprobe() ?? throw new TranscodeStepException("ffprobe.exe was not found.");
        var collector = new PacketCollector(0, -1);
        await RunCollectorAsync(context, ffprobe, ["-v", "error", "-show_entries", "packet=stream_index,pts_time,duration_time", "-of", "csv=p=0", path],
            collector, step, step == EncodeStep.GoProTelemetry ? "Checking the kept GoPro telemetry" : "Checking the prepared tracks against the source", cancellationToken, logCommand: false)
            .ConfigureAwait(false);
        return collector.Stream(0) is { } stream ? stream with { Index = sourceIndex } : new StreamTimes(sourceIndex, 0, 0, 0);
    }

    private Task<long> RunFfmpegAsync(
        RunContext context,
        IReadOnlyList<string> arguments,
        Func<FfmpegProgressBlock, TranscodeProgress> toProgress,
        CancellationToken cancellationToken,
        string? reads = null) =>
        RunFfmpegAsync(context, arguments, block => context.Progress.Report(toProgress(block)), null, cancellationToken, reads: reads);

    /// <summary>
    /// Runs FFmpeg; with a tag (a part running beside others), its output lines and exit are marked in the log; <paramref name="onOutput"/>
    /// sees every line of its log. With <paramref name="reads"/> (a file it reads through), each progress report's position is at least
    /// the share of that file read — FFmpeg's own time follows the last packet written, and a subtitle track of 506 pictures over 2:18 h
    /// stood at 0 % while the whole 83 GB source was read.
    /// </summary>
    private async Task<long> RunFfmpegAsync(
        RunContext context,
        IReadOnlyList<string> arguments,
        Action<FfmpegProgressBlock> onProgress,
        string? tag,
        CancellationToken cancellationToken,
        Action<string>? onOutput = null,
        string? reads = null)
    {
        var commandLine = CommandLine(context.Ffmpeg, arguments);
        lock (context.Commands)
        {
            context.Commands.Add(commandLine);
        }

        context.Log.Command(commandLine);
        var parser = new FfmpegProgressParser();
        long lastFrame = 0;
        void Output(string line)
        {
            onOutput?.Invoke(line);
            context.Log.Output(tag is null ? line : $"[{tag}] {line}");
        }

        var readSize = reads is null ? 0 : FileLength(Path.Combine(context.Targets.WorkFolder, reads));
        LongRunningProcess? started = null;
        using var process = LongRunningProcess.Start(new LongProcessRequest(context.Ffmpeg, arguments, context.Targets.WorkFolder, ProcessorsToUse()), line =>
        {
            if (parser.Feed(line) is { } block)
            {
                lastFrame = block.Frame;
                if (readSize > 0 && started?.BytesRead() is { } read && ReadPosition(read, readSize, context.Plan.Source.Duration) is var byBytes && byBytes > block.OutTime)
                {
                    block = block with { OutTime = byBytes };
                }

                onProgress(block);
            }
        }, logger, Output);
        started = process;
        context.Run.Attach(process);
        int exitCode;
        try
        {
            exitCode = await process.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            context.Run.Detach(process);
        }

        context.Log.Step(tag is null ? $"ffmpeg exited with code {exitCode}" : $"ffmpeg exited with code {exitCode} ({tag})");
        if (exitCode != 0)
        {
            throw new TranscodeStepException($"FFmpeg failed (exit code {exitCode}): {LastError(process)}");
        }

        return lastFrame;
    }

    /// <summary>
    /// Runs a helper tool step (dovi_tool, hdr10plus_tool, a plain FFmpeg copy). These print no progress, so a step that reads one
    /// file through (<paramref name="reads"/> — absolute or in the work folder) is followed by the bytes the tool has read against
    /// the file's size: dovi_tool reads an 83 GB 4K source for ≈ 13 minutes, and the step stood at 0 % all that time.
    /// </summary>
    private async Task RunToolAsync(
        RunContext context,
        string tool,
        IReadOnlyList<string> arguments,
        EncodeStep step,
        string stage,
        CancellationToken cancellationToken,
        bool collectWarnings = false,
        string? reads = null)
    {
        var commandLine = CommandLine(tool, arguments);
        context.Commands.Add(commandLine);
        context.Log.Section(stage);
        context.Log.Command(commandLine);
        ReportStep(context, step, stage);
        var output = new List<string>();
        using var process = LongRunningProcess.Start(new LongProcessRequest(tool, arguments, context.Targets.WorkFolder, ProcessorsToUse()), line =>
        {
            lock (output)
            {
                output.Add(line);
            }

            context.Log.Output(line);
        }, logger, context.Log.Output);
        context.Run.Attach(process);
        using var following = new CancellationTokenSource();
        var follow = reads is null ? Task.CompletedTask : FollowReadingAsync(context, process, step, stage, reads, following.Token);
        int exitCode;
        try
        {
            exitCode = await process.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await following.CancelAsync().ConfigureAwait(false);
            await follow.ConfigureAwait(false);
            context.Run.Detach(process);
        }

        context.Log.Step($"{Path.GetFileName(tool)} exited with code {exitCode}");
        string all;
        lock (output)
        {
            all = string.Join('\n', output.Concat(process.StandardErrorTail()));
        }

        // dovi_tool / hdr10plus_tool pad or drop metadata at the end when the counts differ — never accepted silently.
        if (all.Contains("mismatched lengths", StringComparison.OrdinalIgnoreCase))
        {
            throw new TranscodeStepException($"{Path.GetFileName(tool)} reported a frame-count mismatch between the metadata and the video.");
        }

        if (exitCode != 0)
        {
            throw new TranscodeStepException($"{Path.GetFileName(tool)} failed (exit code {exitCode}): {LastError(process)}");
        }

        if (collectWarnings && all.Contains("warning", StringComparison.OrdinalIgnoreCase))
        {
            context.Notes.Add($"{Path.GetFileName(tool)}: {all.Split('\n').First(line => line.Contains("warning", StringComparison.OrdinalIgnoreCase)).Trim()}");
        }
    }

    /// <summary>Reports a tool step's progress once a second by the bytes the tool has read, until the step ends.</summary>
    private static async Task FollowReadingAsync(RunContext context, LongRunningProcess process, EncodeStep step, string stage, string file, CancellationToken cancellationToken)
    {
        var size = FileLength(Path.Combine(context.Targets.WorkFolder, file));
        if (size <= 0)
        {
            return; // no size, no share — the step runs on without a percent, as before
        }

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                if (process.BytesRead() is not { } read)
                {
                    return;
                }

                var position = ReadPosition(read, size, context.Plan.Source.Duration);
                if (position > TimeSpan.Zero)
                {
                    context.Progress.Report(new TranscodeProgress(1, 1, stage, 0, 0, position, 0) { Step = step });
                }
            }
        }
        catch (OperationCanceledException)
        {
            // The step ended.
        }
    }

    /// <summary>Returns a file's size, or 0 when it cannot be read.</summary>
    private static long FileLength(string path)
    {
        try
        {
            return new FileInfo(path).Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    /// <summary>
    /// How far a tool step that reads one file through is, as a position in the film (pure; tested) — the queue shows a step's
    /// percent by its position: the bytes read against the file's size, never the whole before the tool has ended (it may read
    /// a little more than the file: its own program files, a second small input).
    /// </summary>
    /// <param name="bytesRead">Bytes the tool has read so far.</param>
    /// <param name="fileBytes">Size of the file it reads through.</param>
    /// <param name="duration">The film's duration.</param>
    /// <returns>The position, or zero when nothing can be said.</returns>
    internal static TimeSpan ReadPosition(long bytesRead, long fileBytes, TimeSpan duration)
    {
        if (bytesRead <= 0 || fileBytes <= 0 || duration <= TimeSpan.Zero)
        {
            return TimeSpan.Zero;
        }

        return duration * Math.Min(0.999, (double)bytesRead / fileBytes);
    }

    private async Task ExtractProfile7RpuAsync(RunContext context, CancellationToken cancellationToken)
    {
        var dovi = tools.Find(HelperTool.DoviTool).Path ?? throw new TranscodeStepException("dovi_tool is missing — download it in Settings → Media tools.");
        await RunToolAsync(context, dovi, ["-m", "2", "extract-rpu", context.Plan.Source.Path, "-o", RpuFile], EncodeStep.ReadDolbyVision, "Reading the Dolby Vision metadata", cancellationToken,
            reads: context.Plan.Source.Path).ConfigureAwait(false);
        var info = new List<string>();
        using (var process = LongRunningProcess.Start(new LongProcessRequest(dovi, ["info", "-i", RpuFile, "-s"], context.Targets.WorkFolder, null), info.Add, logger))
        {
            await process.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        foreach (var line in info)
        {
            context.Log.Output(line);
        }

        if (info.Any(line => line.Contains("FEL", StringComparison.Ordinal)))
        {
            throw new TranscodeStepException("Dolby Vision profile 7 with a full enhancement layer (FEL) cannot be kept — choose \"Fall back to HDR10\".");
        }
    }

    /// <summary>
    /// Adds the converted Dolby Vision profile 7 metadata to the encoded video; returns the raw HEVC stream for the mux and the file of
    /// its frame times (a raw stream has none of its own), or <see langword="null"/> when mkvpropedit is missing (then the regular rhythm).
    /// </summary>
    private async Task<(string Video, string? Timestamps)> InjectProfile7RpuAsync(RunContext context, CancellationToken cancellationToken)
    {
        var dovi = tools.Find(HelperTool.DoviTool).Path ?? throw new TranscodeStepException("dovi_tool is missing.");
        var timestamps = await WriteVideoTimestampsAsync(context, cancellationToken).ConfigureAwait(false);
        await RunToolAsync(context, context.Ffmpeg, ["-hide_banner", "-nostdin", "-y", "-i", VideoFile, "-map", "0:v:0", "-c", "copy", "-bsf:v", "hevc_mp4toannexb", "-f", "hevc", "video.hevc"],
            EncodeStep.AddDolbyVision, "Adding Dolby Vision (taking the video out of its file)", cancellationToken, reads: VideoFile).ConfigureAwait(false);
        await RunToolAsync(context, dovi, ["inject-rpu", "-i", "video.hevc", "--rpu-in", RpuFile, "-o", "dv.hevc"], EncodeStep.AddDolbyVision, "Adding Dolby Vision", cancellationToken,
            collectWarnings: true, reads: "video.hevc").ConfigureAwait(false);
        fileSystem.DeleteFileIfExists(Path.Combine(context.Targets.WorkFolder, "video.hevc")); // the app's own intermediate file
        return ("dv.hevc", timestamps);
    }

    /// <summary>mkvpropedit next to mkvmerge (MKVToolNix ships both), or <see langword="null"/>.</summary>
    private static string? MkvPropEdit(RunContext context) =>
        Path.Combine(Path.GetDirectoryName(context.MkvMerge) ?? string.Empty, "mkvpropedit.exe") is var path && File.Exists(path) ? path : null;

    /// <summary>
    /// Writes the encoded video's own frame times for mkvmerge (timestamp format v2): the raw stream that dovi_tool writes has no times,
    /// and a fixed frame duration put an off-grid source's frames back on the grid (measured 2026-11-24: 216 of 288 frames 8 ms off).
    /// </summary>
    private async Task<string?> WriteVideoTimestampsAsync(RunContext context, CancellationToken cancellationToken)
    {
        if (MkvPropEdit(context) is null)
        {
            context.Log.Step("mkvpropedit was not found next to mkvmerge: the Dolby Vision video gets the regular frame rhythm (an off-rhythm source's frames move by a few milliseconds).");
            logger.LogWarning("Encode of {Source}: mkvpropedit not found next to {MkvMerge} — the Dolby Vision video is muxed on the regular frame rhythm", context.Plan.Source.Path, context.MkvMerge);
            return null;
        }

        var ffprobe = ffmpegLocator.FindFfprobe() ?? throw new TranscodeStepException("ffprobe.exe was not found.");
        var collector = new PacketCollector(0, 0);
        await RunCollectorAsync(context, ffprobe, ["-v", "error", "-select_streams", "v:0", "-show_entries", "packet=stream_index,pts_time,duration_time", "-of", "csv=p=0", VideoFile],
            collector, EncodeStep.AddDolbyVision, "Adding Dolby Vision (reading the video's frame times)", cancellationToken, logCommand: false).ConfigureAwait(false);
        var times = collector.SortedVideoTimes();
        if (times.Count == 0)
        {
            context.Log.Step("The video's frame times could not be read: the Dolby Vision video gets the regular frame rhythm.");
            return null;
        }

        await fileSystem.WriteAllTextAtomicAsync(Path.Combine(context.Targets.WorkFolder, MkvMergeCommandBuilder.VideoTimestampsFile), MkvMergeCommandBuilder.TimestampsV2(times),
            CancellationToken.None).ConfigureAwait(false);
        context.Log.Step(string.Create(CultureInfo.InvariantCulture,
            $"Frame times for mkvmerge: {times.Count:N0} frames of the encoded video, {times[0]:0.000}–{times[^1]:0.000} s → {MkvMergeCommandBuilder.VideoTimestampsFile} (every frame keeps its own time; mkvpropedit then sets the frame rate)."));
        return MkvMergeCommandBuilder.VideoTimestampsFile;
    }

    /// <summary>
    /// Sets the video track's default duration after a mux with a timestamp file (mkvmerge writes none then, and the frame rate would
    /// read 500/21). A failure only costs the header — logged, the encode goes on.
    /// </summary>
    private async Task SetDefaultDurationAsync(RunContext context, CancellationToken cancellationToken)
    {
        if (MkvPropEdit(context) is not { } mkvpropedit || MkvMergeCommandBuilder.DefaultDuration(context.Targets.PartialPath, context.Plan.Source.Timing) is not { } arguments)
        {
            return;
        }

        var commandLine = CommandLine(mkvpropedit, arguments);
        context.Commands.Add(commandLine);
        context.Log.Command(commandLine);
        var result = await processes.RunAsync(new ProcessRequest(mkvpropedit, arguments, context.Targets.WorkFolder, TimeSpan.FromMinutes(10)), null, cancellationToken).ConfigureAwait(false);
        context.Log.Step($"mkvpropedit exited with code {result.ExitCode}");
        if (result.ExitCode >= 2 || result.TimedOut)
        {
            context.Notes.Add($"The frame rate could not be written into the file's header (mkvpropedit, exit code {result.ExitCode}) — players work it out from the frame times.");
            logger.LogWarning("Encode of {Source}: mkvpropedit failed (exit code {ExitCode}): {Error}", context.Plan.Source.Path, result.ExitCode, (result.StandardOutput + result.StandardError).Trim());
        }
    }

    private async Task<long> CountFramesAsync(string path, string workFolder, CancellationToken cancellationToken)
    {
        var ffprobe = ffmpegLocator.FindFfprobe() ?? throw new TranscodeStepException("ffprobe.exe was not found.");
        var result = await processes.RunAsync(
            new ProcessRequest(ffprobe, ["-v", "error", "-select_streams", "v:0", "-count_packets", "-show_entries", "stream=nb_read_packets", "-of", "csv=p=0", path], workFolder, CountTimeout),
            null,
            cancellationToken).ConfigureAwait(false);
        return result.Succeeded && long.TryParse(result.StandardOutput.Trim().TrimEnd(','), NumberStyles.Integer, CultureInfo.InvariantCulture, out var frames) ? frames : -1;
    }

    private string Fingerprint(TranscodePlan plan, IReadOnlyList<EncodePart> parts)
    {
        // Everything that shapes the video of a part: the exact command of part 2 (codec, preset, CRF, x265 parameters, HDR, the seek
        // on the source's frame times), the split and the source file. Audio and subtitle settings are stages of their own.
        var sample = parts.Count > 1 ? parts[1] : parts[0];
        var arguments = FfmpegTranscodeCommandBuilder.BuildPart(plan, new TranscodePaths(plan.Source.Path, "part.mkv", null, null), sample);
        return Hash(arguments.Append(string.Create(CultureInfo.InvariantCulture, $"{parts.Count}|{SourceIdentity(plan)}")));
    }

    private static string OnePieceFingerprint(TranscodePlan plan, TranscodePaths paths) =>
        Hash(FfmpegTranscodeCommandBuilder.Build(plan, paths with { OutputPath = VideoFile }, plan.IsTwoPass ? TranscodePass.Second : TranscodePass.Single, film: true).Append(SourceIdentity(plan)));

    private static string SourceIdentity(TranscodePlan plan)
    {
        var source = new FileInfo(plan.Source.Path);
        return string.Create(CultureInfo.InvariantCulture, $"{source.Length}|{source.LastWriteTimeUtc.Ticks}|{ManifestVersion}");
    }

    private static string Hash(IEnumerable<string> parts) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', parts))));

    private static List<(long Frame, double Milliseconds)> Gaps(IReadOnlyList<double> times, double framesPerSecond)
    {
        var gaps = new List<(long Frame, double Milliseconds)>();
        var limit = 1.5 / framesPerSecond;
        for (var i = 1; i < times.Count; i++)
        {
            if (times[i] - times[i - 1] > limit)
            {
                gaps.Add((i, (times[i] - times[i - 1]) * 1000));
            }
        }

        return gaps;
    }

    private PartsManifest? ReadManifest(string workFolder) => ReadJson<PartsManifest>(Path.Combine(workFolder, ManifestFile));

    private T? ReadJson<T>(string path)
        where T : class
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json) : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or NotSupportedException)
        {
            logger.LogWarning(ex, "{Path} cannot be read; that stage starts again", path);
            return null;
        }
    }

    private Task WriteManifestAsync(string workFolder, PartsManifest manifest) => WriteJsonAsync(Path.Combine(workFolder, ManifestFile), manifest);

    private Task WriteManifestTextAsync(string workFolder, string json) =>
        fileSystem.WriteAllTextAtomicAsync(Path.Combine(workFolder, ManifestFile), json, CancellationToken.None); // a finished part is always recorded

    private Task WriteJsonAsync<T>(string path, T value) =>
        // Never cancelled half-way: a finished part or stage must be recorded.
        fileSystem.WriteAllTextAtomicAsync(path, JsonSerializer.Serialize(value, Json), CancellationToken.None);

    private void RemoveUnfinishedParts(string workFolder, PartsManifest manifest)
    {
        if (!Directory.Exists(workFolder))
        {
            return;
        }

        var finished = manifest.Finished.Select(part => PartFileName(part.Number)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.EnumerateFiles(workFolder, "part-*.mkv"))
        {
            if (!finished.Contains(Path.GetFileName(file)))
            {
                fileSystem.DeleteFileIfExists(file); // an unfinished part of an interrupted run (the app's own file)
            }
        }
    }

    private void DeleteParts(string workFolder)
    {
        if (Directory.Exists(workFolder))
        {
            foreach (var file in Directory.EnumerateFiles(workFolder, "part-*.mkv").Append(Path.Combine(workFolder, ManifestFile)))
            {
                fileSystem.DeleteFileIfExists(file);
            }
        }
    }

    private int? ProcessorsToUse()
    {
        var free = settings.Current.Encode?.LeaveCoresFree ?? 0;
        return free > 0 ? Math.Max(2, Environment.ProcessorCount - free) : null;
    }

    private void CleanUp(TranscodeTargets targets)
    {
        try
        {
            if (OutputNamingPolicy.IsPartial(targets.PartialPath))
            {
                fileSystem.DeleteFileIfExists(targets.PartialPath);
            }
        }
        catch (IOException ex)
        {
            logger.LogWarning(ex, "The unfinished output {Path} could not be removed", targets.PartialPath);
        }
    }

    private static string LastError(LongRunningProcess process)
    {
        var lines = process.StandardErrorTail().Where(line => !string.IsNullOrWhiteSpace(line)).TakeLast(3).ToList();
        return lines.Count == 0 ? "no error output" : string.Join(" | ", lines.Select(line => line.Trim()));
    }

    private static string CommandLine(string executable, IEnumerable<string> arguments) =>
        string.Join(' ', new[] { Quote(Path.GetFileName(executable)) }.Concat(arguments.Select(Quote)));

    private static string Quote(string argument) =>
        argument.Length == 0 ? "\"\"" : argument.Any(c => c is ' ' or '"' or '&' or '(' or ')' or '[' or ']') ? $"\"{argument.Replace("\"", "\\\"", StringComparison.Ordinal)}\"" : argument;

    /// <summary>The first picture of a part's run, read from FFmpeg's log on its reading thread.</summary>
    private sealed class FirstPictureReading
    {
        private readonly Lock _gate = new();
        private double? _time;
        private double? _truth;
        private Task<bool>? _confirming;

        /// <summary>Gets a value indicating whether the first picture was seen.</summary>
        public bool Seen
        {
            get
            {
                lock (_gate)
                {
                    return _time is not null;
                }
            }
        }

        /// <summary>Gets its time after the seek point.</summary>
        public double Time
        {
            get
            {
                lock (_gate)
                {
                    return _time ?? 0;
                }
            }
        }

        /// <summary>Gets or sets where a decode from further back puts the part's first picture.</summary>
        public double? Truth
        {
            get
            {
                lock (_gate)
                {
                    return _truth;
                }
            }

            set
            {
                lock (_gate)
                {
                    _truth = value;
                }
            }
        }

        /// <summary>Gets or sets the running check of a picture away from its expected place: its result tells whether the part is late.</summary>
        public Task<bool>? Confirming
        {
            get
            {
                lock (_gate)
                {
                    return _confirming;
                }
            }

            set
            {
                lock (_gate)
                {
                    _confirming = value;
                }
            }
        }

        /// <summary>Records the picture.</summary>
        /// <param name="time">Its time after the seek point.</param>
        public void Record(double time)
        {
            lock (_gate)
            {
                _time = time;
            }
        }
    }

    /// <summary>Everything one run of the encode shares.</summary>
    private sealed record RunContext(
        string Ffmpeg,
        string MkvMerge,
        TranscodePlan Plan,
        TranscodeTargets Targets,
        TranscodePaths Paths,
        Run Run,
        TranscodeLog Log,
        IProgress<TranscodeProgress> Progress,
        List<string> Commands,
        List<string> Notes)
    {
        /// <summary>Gets why the finished output did not pass the encode's own checks (the joined parts) — it is finished all the same.</summary>
        public List<string> NotVerified { get; } = [];
    }

    /// <summary>The kept progress of an encode in parts (<c>parts.json</c> in the work folder).</summary>
    /// <param name="Version">Format version.</param>
    /// <param name="Fingerprint">Hash of what shapes the video (a change starts the encode again).</param>
    /// <param name="TotalFrames">Frames of the film.</param>
    /// <param name="Parts">Number of parts.</param>
    /// <param name="Finished">Finished parts.</param>
    /// <param name="OnePiece">The source could not be cut frame-exactly: it is encoded in one piece.</param>
    private sealed record PartsManifest(int Version, string Fingerprint, long TotalFrames, int Parts, List<FinishedPart> Finished, bool OnePiece)
    {
        /// <summary>
        /// Gets or sets the clock time the video took so far over every attempt, without pauses (parts at once overlap);
        /// 0 in a manifest written before.
        /// </summary>
        public double VideoSeconds { get; set; }

        /// <summary>Returns the clock time of the finished parts: <see cref="VideoSeconds"/>, or the parts' own times added up.</summary>
        /// <returns>Seconds.</returns>
        public double EncodeSeconds() => VideoSeconds > 0 ? VideoSeconds : Finished.Sum(part => part.Seconds);
    }

    /// <summary>One finished part.</summary>
    /// <param name="Number">Part number.</param>
    /// <param name="StartFrame">First frame.</param>
    /// <param name="Frames">Frames (counted in the file).</param>
    /// <param name="Bytes">File size.</param>
    /// <param name="Seconds">Encode time (without pauses).</param>
    private sealed record FinishedPart(int Number, long StartFrame, long Frames, long Bytes, double Seconds);

    /// <summary>The finished stages (<c>stages.json</c>): the fingerprint of what each one was made from.</summary>
    /// <param name="Version">Format version.</param>
    /// <param name="Audio">The audio tracks' run, when prepared.</param>
    /// <param name="Subtitles">The subtitle tracks' run, when prepared.</param>
    /// <param name="Video">The video (<c>video.mkv</c>), when encoded and checked.</param>
    /// <param name="Telemetry">A GoPro clip's telemetry (<c>telemetry.mov</c>), when kept and checked.</param>
    /// <param name="VideoProblem">Why the joined parts did not pass the check — the video is kept and the film finished from it, not verified.</param>
    private sealed record StageManifest(int Version, string? Audio, string? Subtitles, string? Video, string? Telemetry = null, string? VideoProblem = null);

    /// <summary>What one read of the source tells (<c>source-scan.json</c>).</summary>
    /// <param name="Version">Format version.</param>
    /// <param name="SourceBytes">Source size when read.</param>
    /// <param name="SourceWriteTicks">Source last write time when read.</param>
    /// <param name="Streams">Every stream's packets (times from the file start).</param>
    /// <param name="VideoTimes">The video's frame times from the file start, ascending.</param>
    /// <param name="VideoPackets">Video packets (with or without a time).</param>
    private sealed record SourceScan(int Version, long SourceBytes, long SourceWriteTicks, List<StreamTimes> Streams, List<double> VideoTimes, long VideoPackets)
    {
        /// <summary>Gets a value indicating whether every video packet has a time.</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        public bool HasVideoTimes => VideoTimes.Count > 0 && VideoTimes.Count == VideoPackets;
    }

    /// <summary>Collects FFprobe packet lines (<c>stream_index,pts_time,duration_time</c>).</summary>
    /// <param name="fileStart">Start of the file (subtracted from every time).</param>
    /// <param name="videoIndex">The stream whose frame times are kept, or -1.</param>
    private sealed class PacketCollector(double fileStart, int videoIndex)
    {
        private readonly Dictionary<int, (long Packets, double First, double End)> _streams = [];
        private readonly List<double> _videoTimes = [];
        private long _videoPackets;

        /// <summary>Gets the number of lines read.</summary>
        public long Lines { get; private set; }

        /// <summary>Gets the video frames read.</summary>
        public long VideoFrames => _videoPackets;

        /// <summary>Gets the latest time read.</summary>
        public double LatestTime { get; private set; }

        public void Add(string line)
        {
            Lines++;
            var span = line.AsSpan().Trim();
            var first = span.IndexOf(',');
            if (first < 0 || !int.TryParse(span[..first], NumberStyles.Integer, CultureInfo.InvariantCulture, out var stream))
            {
                return;
            }

            var rest = span[(first + 1)..];
            var second = rest.IndexOf(',');
            var ptsText = second < 0 ? rest : rest[..second];
            var durationText = second < 0 ? ReadOnlySpan<char>.Empty : rest[(second + 1)..].TrimEnd(',');
            var hasTime = double.TryParse(ptsText, NumberStyles.Float, CultureInfo.InvariantCulture, out var pts);
            var time = pts - fileStart;
            var end = time + (double.TryParse(durationText, NumberStyles.Float, CultureInfo.InvariantCulture, out var duration) ? duration : 0);
            if (stream == videoIndex)
            {
                _videoPackets++;
                if (hasTime)
                {
                    _videoTimes.Add(time);
                }
            }

            if (!hasTime)
            {
                _streams[stream] = _streams.TryGetValue(stream, out var counted) ? counted with { Packets = counted.Packets + 1 } : (1, 0, 0);
                return;
            }

            LatestTime = Math.Max(LatestTime, time);
            _streams[stream] = _streams.TryGetValue(stream, out var known)
                ? (known.Packets + 1, Math.Min(known.First, time), Math.Max(known.End, end))
                : (1, time, end);
        }

        public List<double> SortedVideoTimes()
        {
            var times = new List<double>(_videoTimes);
            times.Sort();
            return times;
        }

        public StreamTimes? Stream(int index) =>
            _streams.TryGetValue(index, out var stream) ? new StreamTimes(index, stream.Packets, stream.First, stream.End) : null;

        public SourceScan ToScan(long sourceBytes, long sourceWriteTicks) =>
            new(ScanVersion, sourceBytes, sourceWriteTicks, [.. _streams.OrderBy(pair => pair.Key).Select(pair => new StreamTimes(pair.Key, pair.Value.Packets, pair.Value.First, pair.Value.End))],
                SortedVideoTimes(), _videoPackets);
    }

    /// <summary>
    /// The parts of one encode, several of which may run at once: their progress added up into one report (the frames,
    /// speed and size of every running part; the first running part's position, quantizer and bitrate; every part's state for the
    /// bars of <em>Encode details</em>) and the finished ones recorded in <c>parts.json</c> one write after the other, each write with
    /// every part finished so far.
    /// </summary>
    /// <param name="progress">Progress receiver.</param>
    /// <param name="run">The run (paused time).</param>
    /// <param name="parts">The parts.</param>
    /// <param name="totalFrames">Frames of the film.</param>
    /// <param name="manifest">The kept progress; finished parts are added to it.</param>
    private sealed class PartsTracker(IProgress<TranscodeProgress> progress, Run run, IReadOnlyList<EncodePart> parts, long totalFrames, PartsManifest manifest) : IDisposable
    {
        private readonly Lock _gate = new();
        private readonly SemaphoreSlim _writing = new(1, 1);
        private readonly SortedDictionary<int, RunningPart> _running = [];
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly TimeSpan _pausedAtStart = run.Paused;
        private readonly double _secondsBefore = manifest.EncodeSeconds();

        /// <summary>Gets the number of parts.</summary>
        public int Parts => parts.Count;

        /// <summary>Gets the frames of the film.</summary>
        public long TotalFrames => totalFrames;

        /// <summary>Returns the numbers of the parts running now.</summary>
        /// <returns>Part numbers, ascending.</returns>
        public IReadOnlyList<int> RunningParts()
        {
            lock (_gate)
            {
                return [.. _running.Keys];
            }
        }

        /// <summary>Records that a part started.</summary>
        /// <param name="number">Part number.</param>
        /// <param name="position">Where the part starts in the film.</param>
        public void Start(int number, TimeSpan position)
        {
            lock (_gate)
            {
                _running[number] = new RunningPart(position);
            }
        }

        /// <summary>Records that a part ended without being finished.</summary>
        /// <param name="number">Part number.</param>
        public void Stop(int number)
        {
            lock (_gate)
            {
                _running.Remove(number);
            }
        }

        /// <summary>Takes a part's progress and reports the whole encode's.</summary>
        /// <param name="number">Part number.</param>
        /// <param name="block">The part's FFmpeg progress.</param>
        public void Report(int number, FfmpegProgressBlock block)
        {
            lock (_gate)
            {
                if (_running.TryGetValue(number, out var part))
                {
                    part.Block = block;
                    progress.Report(Compose());
                }
            }
        }

        /// <summary>Records a finished part and writes the manifest.</summary>
        /// <param name="finished">The part.</param>
        /// <param name="write">Writes the manifest's JSON.</param>
        /// <returns>The number of finished parts.</returns>
        public async Task<int> FinishAsync(FinishedPart finished, Func<string, Task> write)
        {
            int kept;
            lock (_gate)
            {
                _running.Remove(finished.Number);
                manifest.Finished.Add(finished);
                manifest.VideoSeconds = _secondsBefore + (_clock.Elapsed - (run.Paused - _pausedAtStart)).TotalSeconds;
                kept = manifest.Finished.Count;
            }

            // One write at a time, each taken when it starts: the last write always holds every finished part.
            await _writing.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            try
            {
                string json;
                lock (_gate)
                {
                    json = JsonSerializer.Serialize(manifest, Json);
                }

                await write(json).ConfigureAwait(false);
            }
            finally
            {
                _writing.Release();
            }

            return kept;
        }

        /// <inheritdoc />
        public void Dispose() => _writing.Dispose();

        private TranscodeProgress Compose()
        {
            var blocks = _running.Values.Select(part => part.Block).OfType<FfmpegProgressBlock>().ToList();
            var (number, lead) = _running.First();
            var frames = blocks.Sum(block => block.Frame);
            return new TranscodeProgress(1, 1, "Encoding the video in parts", frames, blocks.Sum(block => block.Fps), lead.Position + (lead.Block?.OutTime ?? TimeSpan.Zero),
                manifest.Finished.Sum(part => part.Bytes) + blocks.Sum(block => block.TotalSize))
            {
                Step = EncodeStep.VideoInParts,
                Part = number,
                Parts = parts.Count,
                PartStates = States(),
                FramesDone = manifest.Finished.Sum(part => part.Frames) + frames,
                TotalFrames = totalFrames,
                Quantizer = lead.Block?.Quantizer,
                BitrateKbps = lead.Block?.BitrateKbps,
                Speed = blocks.Any(block => block.Speed is not null) ? blocks.Sum(block => block.Speed ?? 0) : null,
            };
        }

        private List<PartProgress> States()
        {
            var finished = manifest.Finished.ToDictionary(part => part.Number);
            var states = new List<PartProgress>(parts.Count);
            foreach (var part in parts)
            {
                var length = part.Frames ?? Math.Max(0, totalFrames - part.StartFrame);
                states.Add(finished.TryGetValue(part.Number, out var done)
                    ? new PartProgress(part.Number, done.Frames, done.Frames, PartRunState.Finished, 0)
                    : _running.TryGetValue(part.Number, out var running)
                        ? new PartProgress(part.Number, length, Math.Min(length, running.Block?.Frame ?? 0), PartRunState.Running, running.Block?.Fps ?? 0)
                        : new PartProgress(part.Number, length, 0, PartRunState.Waiting, 0));
            }

            return states;
        }

        /// <summary>A part running now and its latest progress.</summary>
        /// <param name="position">Where the part starts in the film.</param>
        private sealed class RunningPart(TimeSpan position)
        {
            public TimeSpan Position { get; } = position;

            public FfmpegProgressBlock? Block { get; set; }
        }
    }

    /// <summary>An expected failure of one step (message shown to the user).</summary>
    private sealed class TranscodeStepException(string message) : Exception(message);

    /// <summary>A part did not get its exact frame count, or the joined parts are not the source's timeline.</summary>
    private sealed class PartMismatchException(string message) : Exception(message);

    /// <summary>
    /// The handle of a running encode: the current process — or every part running at once — can be suspended, resumed
    /// and sampled (added up).
    /// </summary>
    private sealed class Run : ITranscodeRun
    {
        private readonly Lock _gate = new();
        private readonly Stopwatch _paused = new();
        private readonly List<LongRunningProcess> _current = [];
        private bool _pauseRequested;

        public Task<TranscodeRunOutcome> Completion { get; set; } = Task.FromResult(new TranscodeRunOutcome(false, "Not started.", string.Empty, 0, TimeSpan.Zero, []));

        /// <summary>Gets the total paused time so far.</summary>
        public TimeSpan Paused => _paused.Elapsed;

        public void Attach(LongRunningProcess process)
        {
            lock (_gate)
            {
                _current.Add(process);
                if (_pauseRequested)
                {
                    process.Suspend();
                }
            }
        }

        public void Detach(LongRunningProcess process)
        {
            lock (_gate)
            {
                _current.Remove(process);
            }
        }

        public void Pause()
        {
            lock (_gate)
            {
                _pauseRequested = true;
                foreach (var process in _current)
                {
                    process.Suspend();
                }

                _paused.Start();
            }
        }

        public void Resume()
        {
            lock (_gate)
            {
                _pauseRequested = false;
                foreach (var process in _current)
                {
                    process.Resume();
                }

                _paused.Stop();
            }
        }

        public EncoderProcessSample? SampleProcess()
        {
            LongRunningProcess[] current;
            lock (_gate)
            {
                current = [.. _current];
            }

            var samples = current.Select(process => process.Sample()).OfType<ProcessSample>().ToList();
            if (samples.Count == 0)
            {
                return null;
            }

            var first = samples[0];
            return new EncoderProcessSample(first.ProcessId, first.Name, TimeSpan.FromTicks(samples.Sum(sample => sample.CpuTime.Ticks)),
                samples.Sum(sample => sample.WorkingSetBytes), samples.Sum(sample => sample.ReadBytes), samples.Sum(sample => sample.WriteBytes),
                samples.Sum(sample => sample.Threads), first.Priority, samples.All(sample => sample.HighQos), first.Processors,
                samples.All(sample => sample.IsSuspended), DateTime.UtcNow)
            {
                ProcessIds = [.. samples.Select(sample => sample.ProcessId)],
            };
        }
    }
}
