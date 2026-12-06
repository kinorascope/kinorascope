using System.Globalization;
using Microsoft.Extensions.Logging.Abstractions;
using Kinorascope.Application.Settings;
using Kinorascope.Application.Transcoding;
using Kinorascope.Domain.Transcoding;
using Kinorascope.Infrastructure.Configuration;
using Kinorascope.Infrastructure.FileSystem;
using Kinorascope.Infrastructure.Media;
using Kinorascope.Infrastructure.Media.Tools;
using Kinorascope.Infrastructure.Media.Transcoding;
using Kinorascope.Infrastructure.Processes;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Kinorascope.Infrastructure.Tests.Media;

/// <summary>
/// End-to-end re-encoding on a synthetic clip in a temp folder: probe → plan → FFmpeg encode → rename → verification,
/// and a cancelled encode that leaves nothing behind. The real media libraries are never touched. Skipped without FFmpeg.
/// </summary>
public sealed class TranscodeIntegrationTests : IDisposable
{
    private readonly string _temp = Path.Combine(Path.GetTempPath(), $"mm-transcode-{Guid.NewGuid():N}");
    private readonly DataFolderLayout _layout;
    private readonly GuardedFileSystem _fileSystem;
    private readonly ISettingsStore _settings;
    private readonly FfmpegToolLocator _locator;
    private readonly ExternalProcessRunner _runner = new(NullLogger<ExternalProcessRunner>.Instance);

    // The tests run on the PC's own FFmpeg (8 or newer); the encode's refusal of an older one has its own test.
    private const int AnyFfmpeg = 0;

    public TranscodeIntegrationTests()
    {
        _layout = new DataFolderLayout(Path.Combine(_temp, "data"));
        _fileSystem = new GuardedFileSystem(new ReadOnlyLibraryGuard(NullLogger<ReadOnlyLibraryGuard>.Instance));
        Infrastructure.DependencyInjection.EnsureDataFolder(_layout, _fileSystem);
        _settings = Substitute.For<ISettingsStore>();
        _settings.Current.Returns(new AppSettings());
        _locator = new FfmpegToolLocator(_settings, _layout);
    }

    public void Dispose()
    {
        if (Directory.Exists(_temp))
        {
            Directory.Delete(_temp, recursive: true);
        }
    }

    [Fact]
    public async Task A_synthetic_film_is_encoded_verified_and_renamed_with_the_planned_tracks()
    {
        var ffmpeg = _locator.FindFfmpeg();
        Assert.SkipWhen(ffmpeg is null, "FFmpeg is not installed.");
        Assert.SkipWhen(new HelperToolLocator(_locator, _settings, _layout, _runner, NullLogger<HelperToolLocator>.Instance).Find(HelperTool.MkvToolNix).Path is null, "MKVToolNix is not installed.");
        var ct = TestContext.Current.CancellationToken;
        var sourcePath = Path.Combine(_temp, "Film (2020)", "Film (2020).mkv");
        await CreateSourceAsync(ffmpeg!, sourcePath, 6, ct);

        var probe = new FfprobeTranscodeSourceProbe(_locator, _runner, _settings, _layout, NullLogger<FfprobeTranscodeSourceProbe>.Instance);
        var source = (await probe.ProbeAsync(sourcePath, ct)).Value;
        source.Audio.Select(a => (a.Codec, a.LanguageKey)).ShouldBe([("flac", "eng"), ("aac", "ger")]);
        source.Subtitles.ShouldHaveSingleItem().LanguageKey.ShouldBe("srp");

        var settings = TranscodeSettings.Default with { Preset = X265Preset.Fast, Quality = 28, ExcludedAudioLanguages = ["ger"] };
        var plan = TranscodePlanner.Plan(source, settings, new HdrCapabilities(false, false, false)).Value;
        var output = OutputNamingPolicy.OutputPath(Path.Combine(_temp, "Encodes"), sourcePath, OutputFolderLayout.SourceFolderName, OutputNamingPolicy.X265Suffix).Value;
        var targets = new TranscodeTargets(output, OutputNamingPolicy.PartialPath(output), Path.Combine(_layout.TempRoot, "encode", "t1"), Path.Combine(_layout.LogsRoot, "t1.log"));

        var tools = new HelperToolLocator(_locator, _settings, _layout, _runner, NullLogger<HelperToolLocator>.Instance);
        var transcoder = new FfmpegTranscoder(_locator, tools, _runner, _fileSystem, _settings, NullLogger<FfmpegTranscoder>.Instance) { MinimumFfmpegMajor = AnyFfmpeg };
        var reports = new List<TranscodeProgress>();
        var outcome = await transcoder.Start(plan, targets, new SyncProgress(reports), ct).Completion;

        outcome.Succeeded.ShouldBeTrue(outcome.Error);
        File.Exists(output).ShouldBeTrue();
        File.Exists(targets.PartialPath).ShouldBeFalse();
        Directory.Exists(targets.WorkFolder).ShouldBeFalse();
        output.ShouldEndWith(@"Encodes\Film (2020)\Film (2020) [x265].mkv");
        outcome.Command.ShouldContain("libx265");
        reports.ShouldContain(r => r.Step == EncodeStep.VideoInParts && r.Frame > 0);

        var verifier = new FfmpegTranscodeVerifier(_locator, _runner, _fileSystem, NullLogger<FfmpegTranscodeVerifier>.Instance);
        var verification = await verifier.VerifyAsync(plan, output, targets.WorkFolder + "-verify", new SyncProgress(reports), ct);
        verification.Warnings.ShouldBeEmpty(string.Join(" | ", verification.Warnings));

        // The checklist of Encode details: every step the film needs reported in order — only HDR10+ and Dolby Vision skipped.
        var now = DateTime.UtcNow;
        var checklist = EncodeChecklist.Start(now);
        checklist.Plan(plan, now);
        foreach (var report in reports.Where(r => r.Step is not null))
        {
            checklist.Apply(report.Step!.Value, report.StepState, now, report.SkipReason, report.StepNote, report.Parts, report.VideoDiscarded);
        }

        checklist.Finish(EncodeStepState.Done, now);
        checklist.Rows.Where(row => row.State != EncodeStepState.Done).Select(row => row.Step)
            .ShouldBe([EncodeStep.ReadHdr10Plus, EncodeStep.ReadDolbyVision, EncodeStep.AddDolbyVision], string.Join(" | ", checklist.Rows));
        checklist.Rows.Select(row => row.Step).ShouldContain(EncodeStep.VerifyVmaf);
        verification.Checks.ShouldContain(c => c.StartsWith("1 audio track(s): eng ac3", StringComparison.Ordinal));
        verification.Checks.ShouldContain(c => c.StartsWith("1 subtitle track(s): srp", StringComparison.Ordinal));
        verification.Checks.ShouldContain(c => c.Contains("video frames", StringComparison.Ordinal));
        verification.Checks.ShouldContain("the whole file decodes without errors");
        File.Exists(sourcePath).ShouldBeTrue();
    }

    [Fact]
    public async Task An_encode_refuses_an_ffmpeg_older_than_the_minimum_before_it_writes_anything()
    {
        var ffmpeg = _locator.FindFfmpeg();
        Assert.SkipWhen(ffmpeg is null, "FFmpeg is not installed.");
        var ct = TestContext.Current.CancellationToken;
        var tools = new HelperToolLocator(_locator, _settings, _layout, _runner, NullLogger<HelperToolLocator>.Instance);
        var version = (await tools.FindWithVersionAsync(HelperTool.Ffmpeg, ct)).Version;
        Assert.SkipWhen(FfmpegVersionPolicy.Major(version) is null, "This FFmpeg reports no plain version number.");
        var sourcePath = Path.Combine(_temp, "Old Tool (2020)", "Old Tool (2020).mkv");
        await CreateSourceAsync(ffmpeg!, sourcePath, 2, ct);
        var probe = new FfprobeTranscodeSourceProbe(_locator, _runner, _settings, _layout, NullLogger<FfprobeTranscodeSourceProbe>.Instance);
        var source = (await probe.ProbeAsync(sourcePath, ct)).Value;
        var plan = TranscodePlanner.Plan(source, TranscodeSettings.Default with { Preset = X265Preset.Fast }, new HdrCapabilities(false, false, false)).Value;
        var output = Path.Combine(_temp, "Encodes", "Old Tool (2020) [x265].mkv");
        var targets = new TranscodeTargets(output, OutputNamingPolicy.PartialPath(output), Path.Combine(_layout.TempRoot, "encode", "t-old"), Path.Combine(_layout.LogsRoot, "t-old.log"));

        // The PC's FFmpeg counts as too old when the minimum is one above its own major version.
        var transcoder = new FfmpegTranscoder(_locator, tools, _runner, _fileSystem, _settings, NullLogger<FfmpegTranscoder>.Instance)
        {
            MinimumFfmpegMajor = FfmpegVersionPolicy.Major(version)!.Value + 1,
        };
        var outcome = await transcoder.Start(plan, targets, new SyncProgress([]), ct).Completion;

        outcome.Succeeded.ShouldBeFalse();
        outcome.Error.ShouldNotBeNull().ShouldContain($"FFmpeg {version} is too old to encode with");
        outcome.Command.ShouldBeEmpty();
        File.Exists(output).ShouldBeFalse();
        File.Exists(targets.PartialPath).ShouldBeFalse();
        (await File.ReadAllTextAsync(targets.LogPath, ct)).ShouldContain($"FFmpeg {version} — {ffmpeg}");
    }

    [Fact]
    public async Task A_cancelled_encode_removes_only_its_unfinished_output()
    {
        var ffmpeg = _locator.FindFfmpeg();
        Assert.SkipWhen(ffmpeg is null, "FFmpeg is not installed.");
        Assert.SkipWhen(new HelperToolLocator(_locator, _settings, _layout, _runner, NullLogger<HelperToolLocator>.Instance).Find(HelperTool.MkvToolNix).Path is null, "MKVToolNix is not installed.");
        var ct = TestContext.Current.CancellationToken;
        var sourcePath = Path.Combine(_temp, "Long (2021)", "Long (2021).mkv");
        await CreateSourceAsync(ffmpeg!, sourcePath, 60, ct);

        var probe = new FfprobeTranscodeSourceProbe(_locator, _runner, _settings, _layout, NullLogger<FfprobeTranscodeSourceProbe>.Instance);
        var source = (await probe.ProbeAsync(sourcePath, ct)).Value;
        var plan = TranscodePlanner.Plan(source, TranscodeSettings.Default with { Preset = X265Preset.VerySlow }, new HdrCapabilities(false, false, false)).Value;
        var output = Path.Combine(_temp, "Encodes", "Long (2021) [x265].mkv");
        var targets = new TranscodeTargets(output, OutputNamingPolicy.PartialPath(output), Path.Combine(_layout.TempRoot, "encode", "t2"), Path.Combine(_layout.LogsRoot, "t2.log"));
        var tools = new HelperToolLocator(_locator, _settings, _layout, _runner, NullLogger<HelperToolLocator>.Instance);
        var transcoder = new FfmpegTranscoder(_locator, tools, _runner, _fileSystem, _settings, NullLogger<FfmpegTranscoder>.Instance) { MinimumFfmpegMajor = AnyFfmpeg };

        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var reports = new List<TranscodeProgress>();
        var run = transcoder.Start(plan, targets, new SyncProgress(reports), cancellation.Token);
        await WaitUntilAsync(() => File.Exists(Path.Combine(targets.WorkFolder, "part-0001.mkv")), ct);
        run.Pause();
        run.SampleProcess().ShouldNotBeNull().IsSuspended.ShouldBeTrue();
        run.Resume();
        await cancellation.CancelAsync();
        var outcome = await run.Completion;

        outcome.Succeeded.ShouldBeFalse();
        outcome.Error.ShouldBe("Cancelled.");
        File.Exists(targets.PartialPath).ShouldBeFalse();
        File.Exists(output).ShouldBeFalse();
        Directory.GetFiles(targets.WorkFolder, "part-*.mkv").ShouldBeEmpty(); // the unfinished part
        transcoder.GetResumeState(targets.WorkFolder).ShouldBeNull();
        File.Exists(sourcePath).ShouldBeTrue();

        transcoder.DiscardProgress(targets.WorkFolder);
        Directory.Exists(targets.WorkFolder).ShouldBeFalse();
    }

    [Fact]
    public async Task An_encode_in_parts_continues_after_a_stop_with_the_finished_parts_and_gives_every_frame_once()
    {
        var ffmpeg = _locator.FindFfmpeg();
        Assert.SkipWhen(ffmpeg is null, "FFmpeg is not installed.");
        Assert.SkipWhen(new HelperToolLocator(_locator, _settings, _layout, _runner, NullLogger<HelperToolLocator>.Instance).Find(HelperTool.MkvToolNix).Path is null, "MKVToolNix is not installed.");
        var ct = TestContext.Current.CancellationToken;
        var sourcePath = Path.Combine(_temp, "Parts (2024)", "Parts (2024).mkv");
        await CreateSourceAsync(ffmpeg!, sourcePath, 12, ct);
        var probe = new FfprobeTranscodeSourceProbe(_locator, _runner, _settings, _layout, NullLogger<FfprobeTranscodeSourceProbe>.Instance);
        var source = (await probe.ProbeAsync(sourcePath, ct)).Value;
        source.Timing.ShouldNotBeNull().IsConstant.ShouldBeTrue();
        var plan = TranscodePlanner.Plan(source, TranscodeSettings.Default with { Preset = X265Preset.Fast, Quality = 26 }, new HdrCapabilities(false, false, false)).Value;
        var output = Path.Combine(_temp, "Encodes", "Parts (2024) [x265].mkv");
        var targets = new TranscodeTargets(output, OutputNamingPolicy.PartialPath(output), Path.Combine(_layout.TempRoot, "encode", "t3"), Path.Combine(_layout.LogsRoot, "encodes", "t3.log"));
        var tools = new HelperToolLocator(_locator, _settings, _layout, _runner, NullLogger<HelperToolLocator>.Instance);
        var transcoder = new FfmpegTranscoder(_locator, tools, _runner, _fileSystem, _settings, NullLogger<FfmpegTranscoder>.Instance) { MinimumFfmpegMajor = AnyFfmpeg, PartLength = TimeSpan.FromSeconds(4) };
        transcoder.PartsOf(plan).ShouldNotBeNull().Count.ShouldBe(3);

        // 1. Stop after the first finished part (as closing the app does).
        using (var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            var run = transcoder.Start(plan, targets, new SyncProgress([]), cancellation.Token);
            await WaitUntilAsync(() => transcoder.GetResumeState(targets.WorkFolder) is not null || run.Completion.IsCompleted, ct);
            await cancellation.CancelAsync();
            (await run.Completion).Succeeded.ShouldBeFalse();
        }

        var kept = transcoder.GetResumeState(targets.WorkFolder).ShouldNotBeNull();
        kept.Parts.ShouldBe(3);
        kept.PartsDone.ShouldBeGreaterThanOrEqualTo(1);
        kept.PartsDone.ShouldBeLessThan(3);
        File.Exists(targets.PartialPath).ShouldBeFalse();

        // 2. The next start continues with the next part and joins all of them with the audio and subtitles.
        var reports = new List<TranscodeProgress>();
        var outcome = await transcoder.Start(plan, targets, new SyncProgress(reports), ct).Completion;
        outcome.Succeeded.ShouldBeTrue(outcome.Error);
        File.Exists(output).ShouldBeTrue();
        Directory.Exists(targets.WorkFolder).ShouldBeFalse();
        reports.ShouldContain(r => r.Parts == 3 && r.FramesDone > kept.FramesDone, string.Join(" | ", reports.Select(r => $"{r.Stage} {r.Part}/{r.Parts} {r.FramesDone}/{r.TotalFrames}")));
        reports.ShouldContain(r => Math.Abs(r.TotalFrames - 288) <= 2); // duration × frame rate (no frame count in this file)
        reports.ShouldNotContain(r => r.Step == EncodeStep.VideoInParts && r.Part == 1);

        var log = await File.ReadAllTextAsync(targets.LogPath, ct);
        log.ShouldContain("Continuing:");
        log.ShouldContain("x265 [info]"); // the verbose FFmpeg / x265 output is in the encode log
        System.Text.RegularExpressions.Regex.Matches(log, "===== Part 1 of 3").Count.ShouldBe(1);

        var verifier = new FfmpegTranscodeVerifier(_locator, _runner, _fileSystem, NullLogger<FfmpegTranscodeVerifier>.Instance);
        var verification = await verifier.VerifyAsync(plan, output, targets.WorkFolder + "-verify", new SyncProgress([]), ct);
        verification.Warnings.ShouldBeEmpty(string.Join(" | ", verification.Warnings));
        verification.Checks.ShouldContain(c => c.Contains("video frames", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Two_parts_at_once_pause_together_and_give_every_frame_once()
    {
        // one encode of a 720p film kept only a third of the processor busy. Parts of a few
        // seconds each (x265 slow), so that pausing and measuring happen while parts run even on an idle machine.
        var ffmpeg = _locator.FindFfmpeg();
        Assert.SkipWhen(ffmpeg is null, "FFmpeg is not installed.");
        var tools = new HelperToolLocator(_locator, _settings, _layout, _runner, NullLogger<HelperToolLocator>.Instance);
        Assert.SkipWhen(tools.Find(HelperTool.MkvToolNix).Path is null, "MKVToolNix is not installed.");
        _settings.Current.Returns(new AppSettings { Encode = new EncodeSettings { PartsAtOnce = 2 } });
        var ct = TestContext.Current.CancellationToken;
        var sourcePath = Path.Combine(_temp, "Together (2024)", "Together (2024).mkv");
        await CreateSourceAsync(ffmpeg!, sourcePath, 24, ct);
        var probe = new FfprobeTranscodeSourceProbe(_locator, _runner, _settings, _layout, NullLogger<FfprobeTranscodeSourceProbe>.Instance);
        var source = (await probe.ProbeAsync(sourcePath, ct)).Value;
        var plan = TranscodePlanner.Plan(source, TranscodeSettings.Default with { Preset = X265Preset.Slow, Quality = 28 }, new HdrCapabilities(false, false, false)).Value;
        var output = Path.Combine(_temp, "Encodes", "Together (2024) [x265].mkv");
        var targets = new TranscodeTargets(output, OutputNamingPolicy.PartialPath(output), Path.Combine(_layout.TempRoot, "encode", "t5"), Path.Combine(_layout.LogsRoot, "encodes", "t5.log"));
        var transcoder = new FfmpegTranscoder(_locator, tools, _runner, _fileSystem, _settings, NullLogger<FfmpegTranscoder>.Instance) { MinimumFfmpegMajor = AnyFfmpeg, PartLength = TimeSpan.FromSeconds(6) };
        transcoder.PartsOf(plan).ShouldNotBeNull().Count.ShouldBe(4);

        var reports = new List<TranscodeProgress>();
        var run = transcoder.Start(plan, targets, new SyncProgress(reports), ct);
        await WaitUntilAsync(() => { lock (reports) { return reports.Any(r => r.RunningParts.Count == 2); } }, ct);
        run.Pause();
        var paused = run.SampleProcess().ShouldNotBeNull();
        paused.Count.ShouldBe(2);
        paused.IsSuspended.ShouldBeTrue();
        run.Resume();
        var outcome = await run.Completion;

        outcome.Succeeded.ShouldBeTrue(outcome.Error);
        List<TranscodeProgress> seen;
        lock (reports)
        {
            seen = [.. reports];
        }

        seen.ShouldContain(r => r.RunningParts.SequenceEqual(new[] { 1, 2 }) && r.Part == 1 && r.FramesDone > 0);
        seen.Where(r => r.Step == EncodeStep.VideoInParts).Select(r => r.FramesDone).ShouldAllBe(done => done <= 576);

        // Every part's state for the bars of Encode details: four parts of 144 frames, the first two running at the start, the
        // last two running after the first two were kept (the step's first report, before any part runs, carries no parts' states).
        var encoding = seen.Where(r => r.Step == EncodeStep.VideoInParts && r.PartStates.Count > 0).ToList();
        encoding.ShouldAllBe(r => r.PartStates.Count == 4 && r.PartStates.Sum(part => part.Frames) == 576);
        encoding.ShouldContain(r => r.PartStates.Select(part => part.State).SequenceEqual(new[] { PartRunState.Running, PartRunState.Running, PartRunState.Waiting, PartRunState.Waiting }));
        encoding.ShouldContain(r => r.PartStates.Take(2).All(part => part.State == PartRunState.Finished && part.Share == 1) && r.PartStates[3].State == PartRunState.Running);
        encoding.ShouldAllBe(r => r.PartStates.All(part => part.FramesDone <= part.Frames));
        var log = await File.ReadAllTextAsync(targets.LogPath, ct);
        log.ShouldContain("Parts at once: 2 (Settings → Encode).");
        log.ShouldContain("(at once with part 1)");
        log.ShouldContain("[part 2] ");
        log.ShouldContain("ffmpeg exited with code 0 (part 2)");
        log.ShouldContain("All 4 parts encoded: 576 frames");
        log.ShouldContain("Video checked: 576 frames, each at the source's time");

        var verifier = new FfmpegTranscodeVerifier(_locator, _runner, _fileSystem, NullLogger<FfmpegTranscodeVerifier>.Instance);
        var verification = await verifier.VerifyAsync(plan, output, targets.WorkFolder + "-verify", new SyncProgress([]), ct);
        verification.Warnings.ShouldBeEmpty(string.Join(" | ", verification.Warnings));
    }

    [Fact]
    public async Task The_app_measures_how_much_of_the_processor_one_part_uses_and_decides_how_many_run_at_once()
    {
        var ffmpeg = _locator.FindFfmpeg();
        Assert.SkipWhen(ffmpeg is null, "FFmpeg is not installed.");
        var tools = new HelperToolLocator(_locator, _settings, _layout, _runner, NullLogger<HelperToolLocator>.Instance);
        Assert.SkipWhen(tools.Find(HelperTool.MkvToolNix).Path is null, "MKVToolNix is not installed.");
        var ct = TestContext.Current.CancellationToken;
        var sourcePath = Path.Combine(_temp, "Measured (2024)", "Measured (2024).mkv");
        await CreateSourceAsync(ffmpeg!, sourcePath, 24, ct);
        var probe = new FfprobeTranscodeSourceProbe(_locator, _runner, _settings, _layout, NullLogger<FfprobeTranscodeSourceProbe>.Instance);
        var source = (await probe.ProbeAsync(sourcePath, ct)).Value;
        var plan = TranscodePlanner.Plan(source, TranscodeSettings.Default with { Preset = X265Preset.Slow, Quality = 28 }, new HdrCapabilities(false, false, false)).Value;
        var output = Path.Combine(_temp, "Encodes", "Measured (2024) [x265].mkv");
        var targets = new TranscodeTargets(output, OutputNamingPolicy.PartialPath(output), Path.Combine(_layout.TempRoot, "encode", "t6"), Path.Combine(_layout.LogsRoot, "encodes", "t6.log"));
        var transcoder = new FfmpegTranscoder(_locator, tools, _runner, _fileSystem, _settings, NullLogger<FfmpegTranscoder>.Instance)
        {
            MinimumFfmpegMajor = AnyFfmpeg,
            PartLength = TimeSpan.FromSeconds(6),
            MeasureAfter = TimeSpan.FromMilliseconds(300),
            MeasureFor = TimeSpan.FromMilliseconds(700),
        };

        var outcome = await transcoder.Start(plan, targets, new SyncProgress([]), ct).Completion;

        outcome.Succeeded.ShouldBeTrue(outcome.Error);
        var log = await File.ReadAllTextAsync(targets.LogPath, ct);
        log.ShouldContain("Parts at once: decided after measuring");
        log.ShouldMatch(@"Parts at once: one part keeps \d+\.\d of \d+ logical processors busy \(\d+ %\) — ");
        log.ShouldContain("Video checked: 576 frames, each at the source's time");
    }

    [Fact]
    public async Task A_source_with_missing_frames_a_late_video_and_sparse_subtitles_keeps_every_frame_at_its_time_and_the_audio_beside_it()
    {
        // Real cases in one clip: a film that lacks two frames after its second one (the nominal seek put
        // part 2 two frames early → two frames twice), a film with a subtitle only now and then (FFmpeg's join stored the audio up to
        // 85 s ahead of its video → no sound after seeking), and a video that starts after the audio must keep its place.
        var ffmpeg = _locator.FindFfmpeg();
        Assert.SkipWhen(ffmpeg is null, "FFmpeg is not installed.");
        var tools = new HelperToolLocator(_locator, _settings, _layout, _runner, NullLogger<HelperToolLocator>.Instance);
        Assert.SkipWhen(tools.Find(HelperTool.MkvToolNix).Path is null, "MKVToolNix is not installed.");
        var ct = TestContext.Current.CancellationToken;
        var sourcePath = Path.Combine(_temp, "Gaps (2022)", "Gaps (2022).mkv");
        Directory.CreateDirectory(Path.GetDirectoryName(sourcePath)!);
        var srt = Path.Combine(_temp, "sparse.srt");
        await File.WriteAllTextAsync(srt, "1\n00:00:01,000 --> 00:00:02,000\nFirst\n\n2\n00:00:52,000 --> 00:00:53,000\nLast\n", ct);
        var created = await _runner.RunAsync(
            new ProcessRequest(ffmpeg!,
            [
                "-hide_banner", "-nostdin", "-y",
                "-itsoffset", "0.5", "-f", "lavfi", "-i", "testsrc2=size=640x360:rate=24:duration=60",
                "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000:duration=61",
                "-i", srt,
                "-map", "0:v", "-map", "1:a", "-map", "2:s",
                "-vf", "select='not(between(n,2,3))'", "-fps_mode:v", "passthrough",
                "-c:v", "libx264", "-preset", "ultrafast", "-crf", "18", "-c:a", "ac3", "-b:a", "192k", "-c:s", "srt",
                "-metadata:s:a:0", "language=eng", "-metadata:s:s:0", "language=eng",
                sourcePath,
            ], _temp, TimeSpan.FromMinutes(2)),
            null,
            ct);
        created.Succeeded.ShouldBeTrue(created.StandardError);

        var probe = new FfprobeTranscodeSourceProbe(_locator, _runner, _settings, _layout, NullLogger<FfprobeTranscodeSourceProbe>.Instance);
        var source = (await probe.ProbeAsync(sourcePath, ct)).Value;
        source.Timing.ShouldNotBeNull().VideoOffsetSeconds.ShouldBe(0.5, 0.01);
        var plan = TranscodePlanner.Plan(source, TranscodeSettings.Default with { Preset = X265Preset.Fast, Quality = 28 }, new HdrCapabilities(false, false, false)).Value;
        PartPolicy.OnePieceReason(plan).ShouldBeNull();
        var output = Path.Combine(_temp, "Encodes", "Gaps (2022) [x265].mkv");
        var targets = new TranscodeTargets(output, OutputNamingPolicy.PartialPath(output), Path.Combine(_layout.TempRoot, "encode", "t4"), Path.Combine(_layout.LogsRoot, "encodes", "t4.log"));
        var transcoder = new FfmpegTranscoder(_locator, tools, _runner, _fileSystem, _settings, NullLogger<FfmpegTranscoder>.Instance) { MinimumFfmpegMajor = AnyFfmpeg, PartLength = TimeSpan.FromSeconds(10) };

        var outcome = await transcoder.Start(plan, targets, new SyncProgress([]), ct).Completion;

        outcome.Succeeded.ShouldBeTrue(outcome.Error);
        outcome.Notes.ShouldBeEmpty(string.Join(" | ", outcome.Notes)); // no fall-back to one piece, no mkvmerge warning
        var log = await File.ReadAllTextAsync(targets.LogPath, ct);
        log.ShouldContain("gap(s) longer than a frame");
        log.ShouldContain("Video checked: 1,438 frames, each at the source's time");
        log.ShouldContain("===== Part 5 of 5");
        log.ShouldContain("mkvmerge exited with code 0");
        outcome.Command.ShouldContain("mkvmerge");

        var verifier = new FfmpegTranscodeVerifier(_locator, _runner, _fileSystem, NullLogger<FfmpegTranscodeVerifier>.Instance);
        var verification = await verifier.VerifyAsync(plan, output, targets.WorkFolder + "-verify", new SyncProgress([]), ct);
        verification.Warnings.ShouldBeEmpty(string.Join(" | ", verification.Warnings));
        verification.Checks.ShouldContain(c => c.StartsWith("audio stored next to its video", StringComparison.Ordinal));
        verification.Checks.ShouldContain(c => c.StartsWith("audio in sync with the video", StringComparison.Ordinal));
        verification.Checks.ShouldContain("1 subtitle track(s): eng subrip");
        Directory.Exists(targets.WorkFolder + "-verify").ShouldBeFalse();

        // The video keeps its place half a second after the audio.
        var starts = await _runner.RunAsync(new ProcessRequest(_locator.FindFfprobe()!, ["-v", "error", "-show_entries", "stream=index,start_time", "-of", "csv=p=0", output], _temp, TimeSpan.FromMinutes(1)), null, ct);
        starts.StandardOutput.ShouldContain("0,0.5");
    }

    [Fact]
    public async Task A_vmaf_sample_pairs_the_same_frames_when_the_encode_s_frames_sit_a_millisecond_or_two_later()
    {
        // A film whose frame at 4142.388 s is at 4142.389 s in the encode; the sample that started at
        // 4142.389 s took that frame from the encode only and compared every picture with the next one — VMAF 33.7 instead of 97.
        // Here the "encode" is the source itself with every frame but the first 2 ms later, and the first sample starts at 15.001 s,
        // between the source's frame at 15.000 s and the copy's at 15.002 s.
        var ffmpeg = _locator.FindFfmpeg();
        Assert.SkipWhen(ffmpeg is null, "FFmpeg is not installed.");
        var ct = TestContext.Current.CancellationToken;
        var sourcePath = Path.Combine(_temp, "Shifted (2010)", "Shifted (2010).mkv");
        Directory.CreateDirectory(Path.GetDirectoryName(sourcePath)!);
        var encoded = Path.Combine(_temp, "Encodes", "Shifted (2010) [x265].mkv");
        Directory.CreateDirectory(Path.GetDirectoryName(encoded)!);
        (await _runner.RunAsync(
            new ProcessRequest(ffmpeg!,
            [
                "-hide_banner", "-nostdin", "-y", "-f", "lavfi", "-i", "testsrc2=size=320x180:rate=24:duration=20", "-vf", "noise=alls=60:allf=t",
                "-c:v", "libx264", "-preset", "ultrafast", "-crf", "12", sourcePath,
            ], _temp, TimeSpan.FromMinutes(2)),
            null,
            ct)).Succeeded.ShouldBeTrue();
        (await _runner.RunAsync(
            new ProcessRequest(ffmpeg!, ["-hide_banner", "-nostdin", "-y", "-i", sourcePath, "-c", "copy", "-bsf:v", @"setts=pts=PTS+if(gt(N\,0)\,2\,0):dts=DTS+if(gt(N\,0)\,2\,0)", encoded],
                _temp, TimeSpan.FromMinutes(2)),
            null,
            ct)).Succeeded.ShouldBeTrue();

        var probe = new FfprobeTranscodeSourceProbe(_locator, _runner, _settings, _layout, NullLogger<FfprobeTranscodeSourceProbe>.Instance);
        var source = (await probe.ProbeAsync(sourcePath, ct)).Value;
        var plan = TranscodePlanner.Plan(source, TranscodeSettings.Default, new HdrCapabilities(false, false, false)).Value;
        plan = plan with { Source = plan.Source with { Duration = TimeSpan.FromSeconds(150.01) } }; // the first of five samples at 10 %: 15.001 s

        var verifier = new FfmpegTranscodeVerifier(_locator, _runner, _fileSystem, NullLogger<FfmpegTranscodeVerifier>.Instance);
        var verification = await verifier.VerifyAsync(plan, encoded, Path.Combine(_layout.TempRoot, "encode", "t9-verify"), new SyncProgress([]), ct);

        verification.VmafMinimum.ShouldNotBeNull().ShouldBeGreaterThan(95); // 27.8 when both files are seeked to 15.001 s
    }

    [Fact]
    public async Task A_test_segment_is_cut_encoded_measured_and_gives_the_same_frame_from_both_files()
    {
        var ffmpeg = _locator.FindFfmpeg();
        Assert.SkipWhen(ffmpeg is null, "FFmpeg is not installed.");
        var ct = TestContext.Current.CancellationToken;
        var sourcePath = Path.Combine(_temp, "Clip (2022)", "Clip (2022).mkv");
        await CreateSourceAsync(ffmpeg!, sourcePath, 20, ct);
        var probe = new FfprobeTranscodeSourceProbe(_locator, _runner, _settings, _layout, NullLogger<FfprobeTranscodeSourceProbe>.Instance);
        var source = (await probe.ProbeAsync(sourcePath, ct)).Value;
        var plan = TranscodePlanner.Plan(source, TranscodeSettings.Default with { Preset = X265Preset.Fast, Quality = 24 }, new HdrCapabilities(false, false, false)).Value;
        var segments = new FfmpegSegmentEncoder(_locator, _runner, _fileSystem, _settings, NullLogger<FfmpegSegmentEncoder>.Instance);
        var folder = Path.Combine(_layout.TempRoot, "segments", "s1");

        var first = await segments.EncodeAsync(plan, new SegmentRequest(TimeSpan.FromSeconds(6), TimeSpan.FromSeconds(8), folder), 1, null, ct);

        first.IsSuccess.ShouldBeTrue(first.Error?.Message);
        var segmentTry = first.Value;
        segmentTry.FrameCount.ShouldBeGreaterThanOrEqualTo(190);
        segmentTry.Length.TotalSeconds.ShouldBe(segmentTry.FrameCount / 24.0, 0.01);
        segmentTry.EncodedBytes.ShouldBeGreaterThan(0);
        segmentTry.EncodedBytes.ShouldBeLessThan(segmentTry.ReferenceBytes);
        segmentTry.VmafMean.ShouldNotBeNull().ShouldBeGreaterThan(80);
        segmentTry.FrameVmaf.Count.ShouldBe(segmentTry.FrameCount);
        segmentTry.Measurement.BytesPerSecond.ShouldBeGreaterThan(0);
        segmentTry.IsHdr.ShouldBeFalse();
        segmentTry.ProcessorShare.ShouldNotBeNull().ShouldBeInRange(0.001, 1);
        Directory.GetFiles(folder, "*.cutting.mkv").ShouldBeEmpty();

        var frames = await segments.ExtractFramesAsync(segmentTry, 50, withDifference: true, ct);
        frames.IsSuccess.ShouldBeTrue(frames.Error?.Message);
        File.Exists(frames.Value.ReferenceImage).ShouldBeTrue();
        File.Exists(frames.Value.EncodedImage).ShouldBeTrue();
        File.Exists(frames.Value.DifferenceImage).ShouldBeTrue();

        // A second try with other settings reuses the cut of the same range.
        var plan2 = TranscodePlanner.Plan(source, TranscodeSettings.Default with { Preset = X265Preset.Fast, Quality = 30 }, new HdrCapabilities(false, false, false)).Value;
        var second = await segments.EncodeAsync(plan2, new SegmentRequest(TimeSpan.FromSeconds(6), TimeSpan.FromSeconds(8), folder), 2, null, ct);
        second.Value.ReferencePath.ShouldBe(segmentTry.ReferencePath);
        second.Value.EncodedBytes.ShouldBeLessThan(segmentTry.EncodedBytes);
        Directory.GetFiles(folder, "ref-*.mkv").Length.ShouldBe(1);

        // The analysis reads the original's bytes of the same cut; the try projects the film by the share of them it keeps.
        var reference = await segments.ReferenceBytesAsync(plan, new SegmentRequest(TimeSpan.FromSeconds(6), TimeSpan.FromSeconds(8), folder), ct);
        reference.Value.ShouldBe(segmentTry.ReferenceBytes);
        Directory.GetFiles(folder, "ref-*.mkv").Length.ShouldBe(1);
        segmentTry.FilmVideoBytes.ShouldBe(FileSizePolicy.SourceVideoBytes(source));
        segmentTry.FilmLength.ShouldBe(source.Duration);
        segmentTry.Measurement.BytesPerSecond.ShouldBe((double)segmentTry.EncodedBytes / segmentTry.ReferenceBytes * segmentTry.FilmVideoBytes / source.Duration.TotalSeconds, 1e-6);

        // Another range not cut yet is cut for the analysis alone.
        var other = await segments.ReferenceBytesAsync(plan, new SegmentRequest(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5), folder), ct);
        other.Value.ShouldBeGreaterThan(0);
        Directory.GetFiles(folder, "ref-*.mkv").Length.ShouldBe(2);
        Directory.GetFiles(folder, "*.cutting.mkv").ShouldBeEmpty();
    }

    [Fact]
    public async Task The_difference_of_an_mp4_original_and_its_matroska_copy_is_black()
    {
        // An MP4 keeps 1001/30000, Matroska rounds to ms: after the seek frame 2 of the MP4 sits at 16.68 ms and the copy's at 16.95 ms;
        // paired by time, blend passed the original through (seen when comparing a GoPro clip).
        var ffmpeg = _locator.FindFfmpeg();
        Assert.SkipWhen(ffmpeg is null, "FFmpeg is not installed.");
        var ct = TestContext.Current.CancellationToken;
        var original = Path.Combine(_temp, "Trip", "GX010001.MP4");
        var copy = Path.Combine(_temp, "Encodes", "GX010001 [copy].mkv");
        Directory.CreateDirectory(Path.GetDirectoryName(original)!);
        Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
        (await _runner.RunAsync(
            new ProcessRequest(ffmpeg!, ["-hide_banner", "-nostdin", "-y", "-f", "lavfi", "-i", "testsrc2=size=320x180:rate=30000/1001:duration=2",
                "-c:v", "libx264", "-preset", "ultrafast", "-crf", "12", original], _temp, TimeSpan.FromMinutes(2)),
            null,
            ct)).Succeeded.ShouldBeTrue();
        (await _runner.RunAsync(new ProcessRequest(ffmpeg!, ["-hide_banner", "-nostdin", "-y", "-i", original, "-c", "copy", copy], _temp, TimeSpan.FromMinutes(2)), null, ct))
            .Succeeded.ShouldBeTrue();
        var probe = new FfprobeTranscodeSourceProbe(_locator, _runner, _settings, _layout, NullLogger<FfprobeTranscodeSourceProbe>.Instance);
        var reference = (await probe.ProbeAsync(original, ct)).Value;
        var encoded = (await probe.ProbeAsync(copy, ct)).Value;
        var film = new FilmCompare("GX010001", original, copy, reference.Timing, encoded.Timing, 30000 / 1001.0, 60, false, false,
            Path.Combine(_layout.TempRoot, "compare", "c1"));
        var segments = new FfmpegSegmentEncoder(_locator, _runner, _fileSystem, _settings, NullLogger<FfmpegSegmentEncoder>.Instance);

        var frames = await segments.ExtractFilmFramesAsync(film, 2, withDifference: true, ct);

        frames.IsSuccess.ShouldBeTrue(frames.Error?.Message);
        var measured = await _runner.RunAsync(
            new ProcessRequest(ffmpeg!, ["-hide_banner", "-nostdin", "-i", frames.Value.DifferenceImage.ShouldNotBeNull(), "-vf",
                "format=yuv444p,signalstats,metadata=print:key=lavfi.signalstats.YMAX", "-f", "null", "-"], _temp, TimeSpan.FromMinutes(1)),
            null,
            ct);
        var brightest = System.Text.RegularExpressions.Regex.Match(measured.StandardError, @"YMAX=(\d+)");
        brightest.Success.ShouldBeTrue(measured.StandardError);
        int.Parse(brightest.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture).ShouldBeLessThanOrEqualTo(16); // black: the same pictures
    }

    [Fact]
    public async Task The_measured_samples_of_a_film_are_kept_and_a_damaged_file_is_measured_again()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = new JsonSuggestSampleStore(_fileSystem, NullLogger<JsonSuggestSampleStore>.Instance);
        var folder = Path.Combine(_layout.TempRoot, "segments", "e1", "suggest");
        (await store.LoadAsync(folder, ct)).ShouldBeEmpty();
        var first = new MeasuredSample("A1", 95.2, 1_000_000, 20.02, 480, 18.5, new DateTime(2026, 10, 21, 20, 0, 0, DateTimeKind.Utc));
        var second = new MeasuredSample("B2", null, 900_000, 20.02, 480, 17.25, new DateTime(2026, 10, 21, 20, 1, 0, DateTimeKind.Utc));

        await store.SaveAsync(folder, [second, first], ct);

        var kept = await store.LoadAsync(folder, ct);
        kept.Keys.Order(StringComparer.Ordinal).ShouldBe(["A1", "B2"]);
        kept["A1"].ShouldBe(first);
        kept["B2"].ShouldBe(second);

        await File.WriteAllTextAsync(Path.Combine(folder, JsonSuggestSampleStore.FileName), "{ not json", ct);
        (await store.LoadAsync(folder, ct)).ShouldBeEmpty();
    }

    [Fact]
    public async Task An_av1_encode_in_parts_is_joined_verified_and_its_test_segment_measured()
    {
        // SVT-AV1 through the same stages — parts (each starts with a keyframe), mkvmerge, the verification expecting AV1.
        var ffmpeg = _locator.FindFfmpeg();
        Assert.SkipWhen(ffmpeg is null, "FFmpeg is not installed.");
        Assert.SkipWhen(new HelperToolLocator(_locator, _settings, _layout, _runner, NullLogger<HelperToolLocator>.Instance).Find(HelperTool.MkvToolNix).Path is null, "MKVToolNix is not installed.");
        var ct = TestContext.Current.CancellationToken;
        var sourcePath = Path.Combine(_temp, "Av1 (2025)", "Av1 (2025).mkv");
        await CreateSourceAsync(ffmpeg!, sourcePath, 12, ct);
        var probe = new FfprobeTranscodeSourceProbe(_locator, _runner, _settings, _layout, NullLogger<FfprobeTranscodeSourceProbe>.Instance);
        var source = (await probe.ProbeAsync(sourcePath, ct)).Value;
        var settings = TranscodeSettings.Default with { Encoder = VideoEncoder.SvtAv1, Preset = X265Preset.Fast, Quality = 35 };
        var plan = TranscodePlanner.Plan(source, settings, new HdrCapabilities(false, false, false)).Value;
        var output = OutputNamingPolicy.OutputPath(Path.Combine(_temp, "Encodes"), sourcePath, OutputFolderLayout.Flat, OutputNamingPolicy.SuffixFor(settings.Encoder)).Value;
        output.ShouldEndWith("Av1 (2025) [AV1].mkv");
        var targets = new TranscodeTargets(output, OutputNamingPolicy.PartialPath(output), Path.Combine(_layout.TempRoot, "encode", "av1"), Path.Combine(_layout.LogsRoot, "encodes", "av1.log"));
        var tools = new HelperToolLocator(_locator, _settings, _layout, _runner, NullLogger<HelperToolLocator>.Instance);
        var transcoder = new FfmpegTranscoder(_locator, tools, _runner, _fileSystem, _settings, NullLogger<FfmpegTranscoder>.Instance) { MinimumFfmpegMajor = AnyFfmpeg, PartLength = TimeSpan.FromSeconds(4) };
        transcoder.PartsOf(plan).ShouldNotBeNull().Count.ShouldBe(3);

        var outcome = await transcoder.Start(plan, targets, new SyncProgress([]), ct).Completion;

        outcome.Succeeded.ShouldBeTrue(outcome.Error);
        outcome.Command.ShouldContain("libsvtav1");
        var encoded = (await probe.ProbeAsync(output, ct)).Value;
        encoded.Video.Codec.ShouldBe("av1");
        encoded.Video.BitDepth.ShouldBe(10);
        var verifier = new FfmpegTranscodeVerifier(_locator, _runner, _fileSystem, NullLogger<FfmpegTranscodeVerifier>.Instance);
        var verification = await verifier.VerifyAsync(plan, output, targets.WorkFolder + "-verify", new SyncProgress([]), ct);
        verification.Warnings.ShouldBeEmpty(string.Join(" | ", verification.Warnings));
        verification.Checks.ShouldContain(c => c.StartsWith("video AV1 1280×720 10-bit", StringComparison.Ordinal));
        verification.Checks.ShouldContain(c => c.Contains("video frames", StringComparison.Ordinal));

        // A test segment with AV1 is measured like x265's (VMAF, sizes).
        var segments = new FfmpegSegmentEncoder(_locator, _runner, _fileSystem, _settings, NullLogger<FfmpegSegmentEncoder>.Instance);
        var folder = Path.Combine(_layout.TempRoot, "segments", "av1");
        var segment = await segments.EncodeAsync(plan, new SegmentRequest(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(6), folder), 1, null, ct);
        segment.IsSuccess.ShouldBeTrue(segment.Error?.Message);
        segment.Value.VmafMean.ShouldNotBeNull().ShouldBeGreaterThan(80);
        segment.Value.EncodedBytes.ShouldBeLessThan(segment.Value.ReferenceBytes);
        File.Exists(sourcePath).ShouldBeTrue();
    }

    [Fact]
    public void The_vmaf_log_gives_the_mean_the_1_percent_low_and_every_frame()
    {
        var frames = string.Join(",", Enumerable.Range(0, 200).Select(i => $"{{\"frameNum\":{i},\"metrics\":{{\"vmaf\":{(i == 7 ? 60 : i == 9 ? 70 : 95)}}}}}"));
        var (mean, low, values) = FfmpegSegmentEncoder.ParseVmafLog($"{{\"frames\":[{frames}],\"pooled_metrics\":{{\"vmaf\":{{\"mean\":94.7}}}}}}");
        mean.ShouldBe(94.7);
        low.ShouldBe(65);
        values.Count.ShouldBe(200);
        FfmpegSegmentEncoder.ParseVmafLog("not json").Frames.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_part_that_starts_late_runs_again_from_further_back_and_every_picture_is_in_its_place()
    {
        // A seek that lands late cannot be made on demand: the test says the first run of part 2 started a second late.
        var (plan, targets, ct) = await PrepareAsync("Late (2024)", 12);
        var transcoder = Transcoder(TimeSpan.FromSeconds(4), (part, attempt) => part == 2 && attempt == 0 ? 1.0 : 0);

        var outcome = await transcoder.Start(plan, targets, new SyncProgress([]), ct).Completion;

        outcome.Succeeded.ShouldBeTrue(outcome.Error);
        outcome.Notes.ShouldHaveSingleItem().ShouldContain("Part 2 started 1.00 s");
        var log = await File.ReadAllTextAsync(targets.LogPath, ct);
        log.ShouldContain("it runs again, decoded from 30 s before its place");
        log.ShouldContain("trim=start=");
        log.ShouldNotContain("in one piece");

        var verification = await Verifier().VerifyAsync(plan, targets.OutputPath, targets.WorkFolder + "-verify", new SyncProgress([]), ct);
        verification.Warnings.ShouldBeEmpty(string.Join(" | ", verification.Warnings));
        verification.NotVerified.ShouldBeEmpty();
        verification.Checks.ShouldContain(c => c.StartsWith("every picture is the original's", StringComparison.Ordinal));
    }

    /// <summary>
    /// On a real file whose seek starts late (such files cannot be made on demand, so a private copy is named by
    /// <c>KINORASCOPE_LATE_SEEK_SOURCE</c>): the late parts are found, encoded again, and every picture ends up in its place.
    /// </summary>
    [Fact]
    public async Task A_real_file_with_late_seeks_is_encoded_with_every_picture_in_its_place()
    {
        var sourcePath = Environment.GetEnvironmentVariable("KINORASCOPE_LATE_SEEK_SOURCE");
        Assert.SkipWhen(string.IsNullOrEmpty(sourcePath), "KINORASCOPE_LATE_SEEK_SOURCE names no file.");
        Assert.SkipWhen(_locator.FindFfmpeg() is null, "FFmpeg is not installed.");
        var ct = TestContext.Current.CancellationToken;
        var probe = new FfprobeTranscodeSourceProbe(_locator, _runner, _settings, _layout, NullLogger<FfprobeTranscodeSourceProbe>.Instance);
        var source = (await probe.ProbeAsync(sourcePath!, ct)).Value;
        var plan = TranscodePlanner.Plan(source, TranscodeSettings.Default with { Preset = X265Preset.Fast, Quality = 26 }, new HdrCapabilities(false, false, false)).Value;
        var output = Path.Combine(_temp, "Encodes", "Late seeks [x265].mkv");
        var targets = new TranscodeTargets(output, OutputNamingPolicy.PartialPath(output), Path.Combine(_layout.TempRoot, "encode", "real"), Path.Combine(_layout.LogsRoot, "encodes", "real.log"));

        // The part length that puts part starts on the file's late places (KINORASCOPE_LATE_SEEK_PART_SECONDS).
        var partLength = double.TryParse(Environment.GetEnvironmentVariable("KINORASCOPE_LATE_SEEK_PART_SECONDS"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var seconds)
            ? TimeSpan.FromSeconds(seconds)
            : PartPolicy.PartLength;

        var outcome = await Transcoder(partLength, null).Start(plan, targets, new SyncProgress([]), ct).Completion;

        outcome.Succeeded.ShouldBeTrue(outcome.Error);
        var keptLog = Environment.GetEnvironmentVariable("KINORASCOPE_LATE_SEEK_LOG");
        if (!string.IsNullOrEmpty(keptLog))
        {
            File.Copy(targets.LogPath, keptLog, overwrite: true);
        }

        outcome.Notes.ShouldContain(note => note.Contains(" late: the key frame before it is no clean start", StringComparison.Ordinal), string.Join(" | ", outcome.Notes));
        var verification = await Verifier().VerifyAsync(plan, output, targets.WorkFolder + "-verify", new SyncProgress([]), ct);
        verification.NotVerified.ShouldBeEmpty(string.Join(" | ", verification.NotVerified));
        verification.Checks.ShouldContain(c => c.StartsWith("every picture is the original's", StringComparison.Ordinal), string.Join(" | ", verification.Checks));
    }

    [Fact]
    public async Task Packet_times_that_differ_from_the_pictures_do_not_stop_a_part()
    {
        // The first picture is not where the packet times say, but a decode from further back puts it there too: nothing is wrong.
        var (plan, targets, ct) = await PrepareAsync("Times (2024)", 12);
        var transcoder = Transcoder(TimeSpan.FromSeconds(4), (part, _) => part == 2 ? 1.0 : 0, part => part == 2 ? 1.0 : 0);

        var outcome = await transcoder.Start(plan, targets, new SyncProgress([]), ct).Completion;

        outcome.Succeeded.ShouldBeTrue(outcome.Error);
        outcome.Notes.ShouldBeEmpty(string.Join(" | ", outcome.Notes));
        var log = await File.ReadAllTextAsync(targets.LogPath, ct);
        log.ShouldContain("Part 2: its first picture is the one a decode from further back gives");
        log.ShouldNotContain("trim=start=");
    }

    [Fact]
    public async Task An_avi_with_b_frames_is_encoded_in_one_piece_with_every_picture_in_its_place()
    {
        // Its packets have no times of their own and a seek lands 1–4 frames early: cut into parts, the picture check found it.
        var ffmpeg = _locator.FindFfmpeg();
        Assert.SkipWhen(ffmpeg is null, "FFmpeg is not installed.");
        Assert.SkipWhen(new HelperToolLocator(_locator, _settings, _layout, _runner, NullLogger<HelperToolLocator>.Instance).Find(HelperTool.MkvToolNix).Path is null, "MKVToolNix is not installed.");
        var ct = TestContext.Current.CancellationToken;
        var sourcePath = Path.Combine(_temp, "Avi (2004)", "Avi (2004).avi");
        Directory.CreateDirectory(Path.GetDirectoryName(sourcePath)!);
        var made = await _runner.RunAsync(
            new ProcessRequest(ffmpeg!,
            [
                "-hide_banner", "-nostdin", "-y", "-f", "lavfi", "-i", "testsrc2=size=640x360:rate=25:duration=12", "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000:duration=12",
                "-c:v", "mpeg4", "-q:v", "4", "-bf", "2", "-g", "50", "-c:a", "libmp3lame", "-b:a", "128k", sourcePath,
            ], _temp, TimeSpan.FromMinutes(2)),
            null,
            ct);
        made.Succeeded.ShouldBeTrue(made.StandardError);
        var probe = new FfprobeTranscodeSourceProbe(_locator, _runner, _settings, _layout, NullLogger<FfprobeTranscodeSourceProbe>.Instance);
        var plan = TranscodePlanner.Plan((await probe.ProbeAsync(sourcePath, ct)).Value, TranscodeSettings.Default with { Preset = X265Preset.Fast, Quality = 26 }, new HdrCapabilities(false, false, false)).Value;
        var output = Path.Combine(_temp, "Encodes", "Avi (2004) [x265].mkv");
        var targets = new TranscodeTargets(output, OutputNamingPolicy.PartialPath(output), Path.Combine(_layout.TempRoot, "encode", "avi"), Path.Combine(_layout.LogsRoot, "encodes", "avi.log"));

        var reports = new List<TranscodeProgress>();
        var outcome = await Transcoder(TimeSpan.FromSeconds(4), null).Start(plan, targets, new SyncProgress(reports), ct).Completion;

        outcome.Succeeded.ShouldBeTrue(outcome.Error);
        (await File.ReadAllTextAsync(targets.LogPath, ct)).ShouldContain("Video in one piece: not every video packet has a time");
        reports.ShouldContain(r => r.Step == EncodeStep.VideoInOnePiece && r.Stage == "Encoding the video in one piece");
        reports.ShouldNotContain(r => r.Step == EncodeStep.VideoInParts || r.VideoDiscarded);
        var verification = await Verifier().VerifyAsync(plan, output, targets.WorkFolder + "-verify", new SyncProgress([]), ct);
        verification.NotVerified.ShouldBeEmpty(string.Join(" | ", verification.NotVerified));
        verification.Checks.ShouldContain(c => c.StartsWith("every picture is the original's", StringComparison.Ordinal));

        // The analysis's samples and a test segment are copy-cut into Matroska, which refused the packets without a time ("Can't write packet
        // with unknown timestamp" — an XviD film's first analysis): the cut gives them one and unpacks the B-frames.
        var segments = new FfmpegSegmentEncoder(_locator, _runner, _fileSystem, _settings, NullLogger<FfmpegSegmentEncoder>.Instance);
        var request = new SegmentRequest(TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(6), Path.Combine(_layout.TempRoot, "segments", "avi"));
        var reference = await segments.ReferenceBytesAsync(plan, request, ct);
        reference.IsSuccess.ShouldBeTrue(reference.Error?.Message);
        var segment = await segments.EncodeAsync(plan, request, 1, null, ct);
        segment.IsSuccess.ShouldBeTrue(segment.Error?.Message);
        segment.Value.ReferenceBytes.ShouldBe(reference.Value);
        segment.Value.FrameCount.ShouldBeGreaterThanOrEqualTo(150);
        segment.Value.FrameVmaf.Count.ShouldBe(segment.Value.FrameCount);
        segment.Value.VmafMean.ShouldNotBeNull().ShouldBeGreaterThan(80);
    }

    [Fact]
    public async Task The_sample_vmaf_pairs_frames_by_number_also_when_the_two_files_name_different_frame_rates()
    {
        // An XviD AVI (2500000/104271) against its encode (24000/1001): numbered by each file's own rate (N/FRAME_RATE), libvmaf paired frames
        // that drifted apart — VMAF 62 for an encode whose every picture was the original's (2026-11-27). Here 25 against 24 fps, the same pictures.
        var ffmpeg = _locator.FindFfmpeg();
        Assert.SkipWhen(ffmpeg is null, "FFmpeg is not installed.");
        var ct = TestContext.Current.CancellationToken;
        var work = Path.Combine(_temp, "vmaf-pairs");
        Directory.CreateDirectory(work);
        await RunToolAsync(ffmpeg!, ["-hide_banner", "-nostdin", "-y", "-v", "error", "-f", "lavfi", "-i", "testsrc2=size=320x180:rate=25:duration=12",
            "-c:v", "mpeg4", "-q:v", "4", "-bf", "2", "-g", "50", "src.avi"], work, ct);
        await RunToolAsync(ffmpeg!, ["-hide_banner", "-nostdin", "-y", "-v", "error", "-i", "src.avi", "-vf", "setpts=N/24/TB", "-r", "24",
            "-c:v", "libx265", "-preset", "ultrafast", "-crf", "18", "-x265-params", "log-level=error", "enc.mkv"], work, ct);

        IReadOnlyList<VmafSampleRange> samples = [new(20, 50), new(200, 60)];
        var graph = FfmpegTranscodeVerifier.PictureAndVmafGraph(0, "picture.log", samples, "format=yuv420p10le", "vmaf_v0.6.1", "4", "vmaf.json");
        await RunToolAsync(ffmpeg!, ["-hide_banner", "-nostdin", "-v", "error", "-i", "enc.mkv", "-i", "src.avi", "-filter_complex", graph,
            "-map", "[pictures]", "-f", "null", "-", "-map", "[quality]", "-f", "null", "-"], work, ct);

        FfmpegTranscodeVerifier.ReadPsnrLog(File.ReadLines(Path.Combine(work, "picture.log"))).Count.ShouldBe(300);
        var frames = FfmpegTranscodeVerifier.ReadVmafFrames(await File.ReadAllTextAsync(Path.Combine(work, "vmaf.json"), ct)).ShouldNotBeNull();
        frames.Count.ShouldBe(110);
        FfmpegTranscodeVerifier.SampleMeans(frames, samples).ShouldAllBe(mean => mean > 90); // N/FRAME_RATE measured 71.0 and 27.5 here
    }

    [Fact]
    public async Task A_film_s_vmaf_is_measured_with_the_picture_check_on_frames_chosen_by_number()
    {
        // A film of two minutes or more: its five VMAF samples come from the run that compares every picture, never from a seek.
        var ffmpeg = _locator.FindFfmpeg();
        Assert.SkipWhen(ffmpeg is null, "FFmpeg is not installed.");
        Assert.SkipWhen(new HelperToolLocator(_locator, _settings, _layout, _runner, NullLogger<HelperToolLocator>.Instance).Find(HelperTool.MkvToolNix).Path is null, "MKVToolNix is not installed.");
        var ct = TestContext.Current.CancellationToken;
        var sourcePath = Path.Combine(_temp, "Long Avi (2005)", "Long Avi (2005).avi");
        Directory.CreateDirectory(Path.GetDirectoryName(sourcePath)!);
        // At a film's rate: the AVI's first packets have no time and its first picture is shown one frame (41.7 ms) after the container's start.
        await RunToolAsync(ffmpeg!, ["-hide_banner", "-nostdin", "-y", "-v", "error", "-f", "lavfi", "-i", "testsrc2=size=320x180:rate=24000/1001:duration=125",
            "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000:duration=125", "-c:v", "mpeg4", "-q:v", "4", "-bf", "2", "-g", "50",
            "-c:a", "libmp3lame", "-b:a", "128k", sourcePath], _temp, ct);
        var probe = new FfprobeTranscodeSourceProbe(_locator, _runner, _settings, _layout, NullLogger<FfprobeTranscodeSourceProbe>.Instance);
        var plan = TranscodePlanner.Plan((await probe.ProbeAsync(sourcePath, ct)).Value, TranscodeSettings.Default with { Preset = X265Preset.Fast, Quality = 20 },
            new HdrCapabilities(false, false, false)).Value;
        var output = Path.Combine(_temp, "Encodes", "Long Avi (2005) [x265].mkv");
        var targets = new TranscodeTargets(output, OutputNamingPolicy.PartialPath(output), Path.Combine(_layout.TempRoot, "encode", "long-avi"), Path.Combine(_layout.LogsRoot, "encodes", "long-avi.log"));
        var outcome = await Transcoder(TimeSpan.FromMinutes(5), null).Start(plan, targets, new SyncProgress([]), ct).Completion;
        outcome.Succeeded.ShouldBeTrue(outcome.Error);

        var reports = new List<TranscodeProgress>();
        var verification = await Verifier().VerifyAsync(plan, output, targets.WorkFolder + "-verify", new SyncProgress(reports), ct);

        verification.Warnings.ShouldBeEmpty(string.Join(" | ", verification.Warnings));
        verification.VmafMean.ShouldNotBeNull().ShouldBeGreaterThan(90);
        verification.Checks.ShouldContain(c => c.StartsWith("every picture is the original's", StringComparison.Ordinal));
        verification.Checks.ShouldContain(c => c.StartsWith("VMAF ", StringComparison.Ordinal));
        reports.ShouldContain(r => r.Step == EncodeStep.VerifyVmaf);
        verification.Checks.ShouldContain(c => c.StartsWith("audio in sync with the video (start within 0 ms", StringComparison.Ordinal), string.Join(" | ", verification.Checks));
    }

    [Fact]
    public async Task An_mp4_s_aac_sound_is_compared_from_its_first_packet_as_the_encode_s_is()
    {
        // An MP4's AAC starts with priming samples before 0: its header says the sound starts at 0, its first packet is 46 ms earlier here.
        // FFmpeg 9 copies that packet into Matroska where it was and the sound plays on time; one file read by its header and the other by
        // its packets made a film in sync 43 ms off. FFmpeg 8 moves the packet to 0 and plays the priming as sound: everything 46 ms
        // late (a click at 1.000 s heard at 1.046 s) — the header's 0 against that 0 called it in sync.
        var ffmpeg = _locator.FindFfmpeg();
        Assert.SkipWhen(ffmpeg is null, "FFmpeg is not installed.");
        var tools = new HelperToolLocator(_locator, _settings, _layout, _runner, NullLogger<HelperToolLocator>.Instance);
        Assert.SkipWhen(tools.Find(HelperTool.MkvToolNix).Path is null, "MKVToolNix is not installed.");
        var ct = TestContext.Current.CancellationToken;
        var version = (await tools.FindAllAsync(ct)).Single(status => status.Tool == HelperTool.Ffmpeg).Version.ShouldNotBeNull();
        var keepsAacTime = int.Parse(version.Split('.', '-')[0], CultureInfo.InvariantCulture) >= 9;
        var sourcePath = Path.Combine(_temp, "Primed Mp4 (2026)", "Primed Mp4 (2026).mp4");
        Directory.CreateDirectory(Path.GetDirectoryName(sourcePath)!);
        await RunToolAsync(ffmpeg!, ["-hide_banner", "-nostdin", "-y", "-v", "error", "-f", "lavfi", "-i", "testsrc2=size=320x180:rate=24000/1001:duration=10",
            "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=22050:duration=10", "-c:v", "libx264", "-preset", "ultrafast", "-bf", "2",
            "-c:a", "aac", "-b:a", "64k", sourcePath], _temp, ct);
        var probe = new FfprobeTranscodeSourceProbe(_locator, _runner, _settings, _layout, NullLogger<FfprobeTranscodeSourceProbe>.Instance);
        var plan = TranscodePlanner.Plan((await probe.ProbeAsync(sourcePath, ct)).Value, TranscodeSettings.Default with { Preset = X265Preset.Fast, Quality = 20 },
            new HdrCapabilities(false, false, false)).Value;
        var output = Path.Combine(_temp, "Encodes", "Primed Mp4 (2026) [x265].mkv");
        var targets = new TranscodeTargets(output, OutputNamingPolicy.PartialPath(output), Path.Combine(_layout.TempRoot, "encode", "primed-mp4"), Path.Combine(_layout.LogsRoot, "encodes", "primed-mp4.log"));
        var outcome = await Transcoder(TimeSpan.FromMinutes(5), null).Start(plan, targets, new SyncProgress([]), ct).Completion;
        outcome.Succeeded.ShouldBeTrue(outcome.Error);

        var verification = await Verifier().VerifyAsync(plan, output, targets.WorkFolder + "-verify", new SyncProgress([]), ct);

        if (keepsAacTime)
        {
            verification.Warnings.ShouldBeEmpty(string.Join(" | ", verification.Warnings));
            verification.Checks.ShouldContain(c => c.StartsWith("audio in sync with the video (start within 0 ms", StringComparison.Ordinal), string.Join(" | ", verification.Checks));
        }
        else
        {
            verification.Warnings.ShouldContain("audio track 1 starts 46 ms off its place against the video compared with the source", string.Join(" | ", verification.Warnings));
        }
    }

    private async Task RunToolAsync(string tool, IReadOnlyList<string> arguments, string folder, CancellationToken cancellationToken)
    {
        var result = await _runner.RunAsync(new ProcessRequest(tool, arguments, folder, TimeSpan.FromMinutes(5)), null, cancellationToken);
        result.Succeeded.ShouldBeTrue(result.StandardError);
    }

    [Fact]
    public async Task A_raw_video_muxed_with_its_frame_times_keeps_an_off_grid_source_s_times_and_its_frame_rate()
    {
        // The Dolby Vision profile 7 path muxes the raw HEVC dovi_tool writes. With a fixed frame duration a source 8 ms off its grid
        // from frame 72 came out on the grid (measured 2026-11-24); the timestamp file keeps every frame's time, mkvpropedit the rate.
        var ffmpeg = _locator.FindFfmpeg();
        Assert.SkipWhen(ffmpeg is null, "FFmpeg is not installed.");
        var mkvmerge = new HelperToolLocator(_locator, _settings, _layout, _runner, NullLogger<HelperToolLocator>.Instance).Find(HelperTool.MkvToolNix).Path;
        Assert.SkipWhen(mkvmerge is null, "MKVToolNix is not installed.");
        var mkvpropedit = Path.Combine(Path.GetDirectoryName(mkvmerge!)!, "mkvpropedit.exe");
        Assert.SkipWhen(!File.Exists(mkvpropedit), "mkvpropedit is not installed.");
        var ffprobe = ffmpeg!.Replace("ffmpeg.exe", "ffprobe.exe", StringComparison.OrdinalIgnoreCase);
        var ct = TestContext.Current.CancellationToken;
        var work = Path.Combine(_temp, "raw");
        Directory.CreateDirectory(work);

        // An HEVC video with B-frames whose frames sit 8 ms after the grid from frame 72 (the times given to mkvmerge).
        await RunAsync(ffmpeg, ["-hide_banner", "-nostdin", "-y", "-f", "lavfi", "-i", "testsrc2=size=320x180:rate=24:duration=12", "-c:v", "libx265", "-preset", "fast",
            "-x265-params", "log-level=error", "-f", "hevc", "video.hevc"]);
        var times = Enumerable.Range(0, 288).Select(i => Math.Round((i * 1000 / 24.0) + (i >= 72 ? 8 : 0)) / 1000).ToList();
        await File.WriteAllTextAsync(Path.Combine(work, MkvMergeCommandBuilder.VideoTimestampsFile), MkvMergeCommandBuilder.TimestampsV2(times), ct);
        var plan = (await PrepareAsync("Raw (2024)", 2)).Plan;
        plan = plan with { Source = plan.Source with { Timing = new VideoTiming(24, 1, true, 0, 0) } };

        await RunAsync(mkvmerge!, [.. MkvMergeCommandBuilder.Build(plan, "video.hevc", true, [], "out.mkv", MkvMergeCommandBuilder.VideoTimestampsFile).Where(a => a != "--gui-mode")]);
        await RunAsync(mkvpropedit, [.. MkvMergeCommandBuilder.DefaultDuration("out.mkv", plan.Source.Timing)!]);

        var probe = await _runner.RunAsync(new ProcessRequest(ffprobe, ["-v", "error", "-select_streams", "v:0", "-show_entries", "packet=pts_time", "-of", "csv=p=0", "out.mkv"], work,
            TimeSpan.FromMinutes(1)), null, ct);
        var sorted = probe.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => double.Parse(line.TrimEnd(','), System.Globalization.CultureInfo.InvariantCulture)).Order().ToList();
        EncodeStagePolicy.CompareTimeline(times, sorted).ShouldSatisfyAllConditions(
            check => check.Passed.ShouldBeTrue(check.Describe()),
            check => check.FramesOffByMoreThanMillisecond.ShouldBe(0));
        sorted[72].ShouldBe(3.008, 0.0005);
        var rate = await _runner.RunAsync(new ProcessRequest(ffprobe, ["-v", "error", "-select_streams", "v:0", "-show_entries", "stream=r_frame_rate", "-of", "csv=p=0", "out.mkv"], work,
            TimeSpan.FromMinutes(1)), null, ct);
        rate.StandardOutput.Trim().TrimEnd(',').ShouldBe("24/1");

        async Task RunAsync(string tool, IReadOnlyList<string> arguments)
        {
            var result = await _runner.RunAsync(new ProcessRequest(tool, arguments, work, TimeSpan.FromMinutes(2)), null, ct);
            result.ExitCode.ShouldBeLessThan(2, $"{Path.GetFileName(tool)}: {result.StandardOutput} {result.StandardError}");
        }
    }

    [Fact]
    public async Task Joined_parts_that_do_not_pass_are_kept_and_the_film_is_finished_from_them()
    {
        // 2026-11-24: 12:43 h of parts were thrown away after the join. Now the film is finished from its parts, not verified — the user
        // decides. The joined video's times are moved by 30 ms from frame 100 (more than half a frame): a join that does not pass.
        var (plan, targets, ct) = await PrepareAsync("Joined (2024)", 12);
        var transcoder = Transcoder(TimeSpan.FromSeconds(4), null, joinedShift: frame => frame >= 100 ? 0.030 : 0);
        var reports = new List<TranscodeProgress>();

        var outcome = await transcoder.Start(plan, targets, new SyncProgress(reports), ct).Completion;

        outcome.Succeeded.ShouldBeTrue(outcome.Error);
        outcome.NotVerified.ShouldHaveSingleItem().ShouldStartWith("The joined video differs from the source");
        File.Exists(targets.OutputPath).ShouldBeTrue();
        List<TranscodeProgress> seen;
        lock (reports)
        {
            seen = [.. reports];
        }

        seen.ShouldContain(r => r.Step == EncodeStep.JoinParts && r.StepState == EncodeStepState.Failed && r.StepNote == outcome.NotVerified[0]);
        seen.ShouldNotContain(r => r.VideoDiscarded || r.Step == EncodeStep.VideoAgainInOnePiece);
        seen.ShouldContain(r => r.Step == EncodeStep.PutTogether);
        var log = await File.ReadAllTextAsync(targets.LogPath, ct);
        log.ShouldContain("the parts are kept: the film is finished from them");
        log.ShouldNotContain("===== Video again in one piece");
        log.ShouldNotContain("===== Video in one piece");
    }

    [Fact]
    public async Task A_part_that_cannot_be_placed_sends_the_film_to_one_piece()
    {
        var (plan, targets, ct) = await PrepareAsync("Stuck (2024)", 12);
        var transcoder = Transcoder(TimeSpan.FromSeconds(4), (part, _) => part == 2 ? 1.0 : 0);
        var reports = new List<TranscodeProgress>();

        var outcome = await transcoder.Start(plan, targets, new SyncProgress(reports), ct).Completion;

        outcome.Succeeded.ShouldBeTrue(outcome.Error);
        outcome.Notes.ShouldContain(note => note.Contains("encoded in one piece instead", StringComparison.Ordinal));

        // The checklist says it: the parts discarded with the reason, then the video again in one piece.
        List<TranscodeProgress> seen;
        lock (reports)
        {
            seen = [.. reports];
        }

        var discard = seen.Where(r => r.VideoDiscarded).ShouldHaveSingleItem();
        discard.Step.ShouldBe(EncodeStep.VideoAgainInOnePiece);
        discard.StepNote.ShouldNotBeNullOrEmpty();
        seen.ShouldContain(r => r.Step == EncodeStep.VideoAgainInOnePiece && r.Stage == "Encoding the video again in one piece" && r.TotalFrames > 0 && r.FramesDone > 0);
        (await File.ReadAllTextAsync(targets.LogPath, ct)).ShouldContain("===== Video again in one piece");
        var verification = await Verifier().VerifyAsync(plan, targets.OutputPath, targets.WorkFolder + "-verify", new SyncProgress([]), ct);
        verification.NotVerified.ShouldBeEmpty(string.Join(" | ", verification.NotVerified));
    }

    [Fact]
    public async Task An_encode_with_a_misplaced_part_is_named_with_its_place_and_is_not_verified()
    {
        // What the encoder wrote for one film: the middle part holds later pictures, with the right number of frames and times.
        var (plan, targets, ct) = await PrepareAsync("Misplaced (2024)", 30);
        Directory.CreateDirectory(Path.GetDirectoryName(targets.OutputPath)!);
        var result = await _runner.RunAsync(
            new ProcessRequest(_locator.FindFfmpeg()!,
            [
                "-hide_banner", "-nostdin", "-y", "-i", plan.Source.Path, "-filter_complex",
                "[0:v]split=3[a][b][c];[a]trim=start_frame=0:end_frame=240,setpts=PTS-STARTPTS[p1];[b]trim=start_frame=252:end_frame=492,setpts=PTS-STARTPTS[p2];" +
                "[c]trim=start_frame=480:end_frame=720,setpts=PTS-STARTPTS[p3];[p1][p2][p3]concat=n=3:v=1:a=0[v]",
                "-map", "[v]", "-c:v", "libx265", "-preset", "ultrafast", "-crf", "24", "-x265-params", "log-level=error", targets.OutputPath,
            ], _temp, TimeSpan.FromMinutes(3)),
            null,
            ct);
        result.Succeeded.ShouldBeTrue(result.StandardError);

        var verification = await Verifier().VerifyAsync(plan, targets.OutputPath, targets.WorkFolder + "-verify", new SyncProgress([]), ct);

        verification.NotVerified.ShouldHaveSingleItem().ShouldContain("0:00:10–0:00:20");
        verification.Warnings.ShouldContain(verification.NotVerified[0]);
        verification.VmafMean.ShouldBeNull();
    }

    [Fact]
    public async Task An_output_that_did_not_pass_is_renamed_and_never_over_an_earlier_one()
    {
        var ct = TestContext.Current.CancellationToken;
        var folder = Path.Combine(_temp, "Encodes");
        Directory.CreateDirectory(folder);
        var output = Path.Combine(folder, "Film (2020) [x265].mkv");
        var transcoder = Transcoder(TimeSpan.FromMinutes(5), null);

        await File.WriteAllTextAsync(output, "first", ct);
        var marked = transcoder.MarkNotVerified(output);
        await File.WriteAllTextAsync(output, "second", ct);
        var again = transcoder.MarkNotVerified(output);

        marked.ShouldEndWith("Film (2020) [x265] [NOT VERIFIED].mkv");
        again.ShouldEndWith("Film (2020) [x265] [NOT VERIFIED 2].mkv");
        (await File.ReadAllTextAsync(marked, ct)).ShouldBe("first");
        (await File.ReadAllTextAsync(again, ct)).ShouldBe("second");
        File.Exists(output).ShouldBeFalse();
    }

    [Fact]
    public async Task A_source_off_its_frame_rate_grid_keeps_its_frame_times_and_its_parts()
    {
        // A concert film (2026-11-24): from frame 72 every frame sits 8 ms after n / 24. The encoder rounded the times onto
        // its frame-rate grid, the joined parts failed the 5 ms check and 12:43 h of parts were thrown away.
        var ffmpeg = _locator.FindFfmpeg();
        Assert.SkipWhen(ffmpeg is null, "FFmpeg is not installed.");
        Assert.SkipWhen(new HelperToolLocator(_locator, _settings, _layout, _runner, NullLogger<HelperToolLocator>.Instance).Find(HelperTool.MkvToolNix).Path is null, "MKVToolNix is not installed.");
        var ct = TestContext.Current.CancellationToken;
        var plain = Path.Combine(_temp, "plain", "Grid.mkv");
        await CreateSourceAsync(ffmpeg!, plain, 12, ct);
        var sourcePath = Path.Combine(_temp, "Grid (2024)", "Grid (2024).mkv");
        Directory.CreateDirectory(Path.GetDirectoryName(sourcePath)!);
        var shift = await _runner.RunAsync(
            new ProcessRequest(ffmpeg!, ["-hide_banner", "-nostdin", "-y", "-i", plain, "-map", "0", "-c", "copy", "-bsf:v", "setts=ts=if(gte(N\\,72)\\,TS+8\\,TS)", sourcePath],
                _temp, TimeSpan.FromMinutes(1)),
            null,
            ct);
        shift.Succeeded.ShouldBeTrue(shift.StandardError);

        var probe = new FfprobeTranscodeSourceProbe(_locator, _runner, _settings, _layout, NullLogger<FfprobeTranscodeSourceProbe>.Instance);
        var source = (await probe.ProbeAsync(sourcePath, ct)).Value;
        var plan = TranscodePlanner.Plan(source, TranscodeSettings.Default with { Preset = X265Preset.Fast, Quality = 26 }, new HdrCapabilities(false, false, false)).Value;
        var output = Path.Combine(_temp, "Encodes", "Grid (2024) [x265].mkv");
        var targets = new TranscodeTargets(output, OutputNamingPolicy.PartialPath(output), Path.Combine(_layout.TempRoot, "encode", "grid"), Path.Combine(_layout.LogsRoot, "encodes", "grid.log"));
        var transcoder = Transcoder(TimeSpan.FromSeconds(4), null);
        transcoder.PartsOf(plan).ShouldNotBeNull().Count.ShouldBe(3);

        var outcome = await transcoder.Start(plan, targets, new SyncProgress([]), ct).Completion;
        outcome.Succeeded.ShouldBeTrue(outcome.Error);
        var log = await File.ReadAllTextAsync(targets.LogPath, ct);
        log.ShouldContain("Video checked:");
        log.ShouldNotContain("in one piece");
        log.ShouldContain("-enc_time_base:v:0 demux");

        // For later analysis the log says how the source follows its rhythm and that the finished file keeps every frame's time.
        log.ShouldContain("Frame rhythm (24/1): 216 of 288 frames off the regular rhythm of 24 fps by more than 1 ms — the first at frame 72 (+8 ms)");
        log.ShouldContain("Finished file's frame times: 288 frames, each at the source's time");

        var times = await _runner.RunAsync(
            new ProcessRequest(ffmpeg!.Replace("ffmpeg.exe", "ffprobe.exe", StringComparison.OrdinalIgnoreCase),
                ["-v", "error", "-select_streams", "v:0", "-show_entries", "packet=pts_time", "-of", "csv=p=0", output], _temp, TimeSpan.FromMinutes(1)),
            null,
            ct);
        var sorted = times.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => double.Parse(line.TrimEnd(','), System.Globalization.CultureInfo.InvariantCulture)).Order().ToList();
        sorted[71].ShouldBe(2.958, 0.0011);
        sorted[72].ShouldBe(3.008, 0.0011, "the source's time, not the grid's 3.000");
        sorted[200].ShouldBe((200 / 24.0) + 0.008, 0.0011);
    }

    private async Task<(TranscodePlan Plan, TranscodeTargets Targets, CancellationToken Token)> PrepareAsync(string name, int seconds)
    {
        var ffmpeg = _locator.FindFfmpeg();
        Assert.SkipWhen(ffmpeg is null, "FFmpeg is not installed.");
        Assert.SkipWhen(new HelperToolLocator(_locator, _settings, _layout, _runner, NullLogger<HelperToolLocator>.Instance).Find(HelperTool.MkvToolNix).Path is null, "MKVToolNix is not installed.");
        var ct = TestContext.Current.CancellationToken;
        var sourcePath = Path.Combine(_temp, name, name + ".mkv");
        await CreateSourceAsync(ffmpeg!, sourcePath, seconds, ct);
        var probe = new FfprobeTranscodeSourceProbe(_locator, _runner, _settings, _layout, NullLogger<FfprobeTranscodeSourceProbe>.Instance);
        var source = (await probe.ProbeAsync(sourcePath, ct)).Value;
        var plan = TranscodePlanner.Plan(source, TranscodeSettings.Default with { Preset = X265Preset.Fast, Quality = 26 }, new HdrCapabilities(false, false, false)).Value;
        var output = Path.Combine(_temp, "Encodes", name + " [x265].mkv");
        var key = Guid.NewGuid().ToString("N");
        return (plan, new TranscodeTargets(output, OutputNamingPolicy.PartialPath(output), Path.Combine(_layout.TempRoot, "encode", key), Path.Combine(_layout.LogsRoot, "encodes", key + ".log")), ct);
    }

    private FfmpegTranscoder Transcoder(TimeSpan partLength, Func<int, int, double>? firstPictureShift, Func<int, double>? probeShift = null, Func<int, double>? joinedShift = null) =>
        new(_locator, new HelperToolLocator(_locator, _settings, _layout, _runner, NullLogger<HelperToolLocator>.Instance), _runner, _fileSystem, _settings, NullLogger<FfmpegTranscoder>.Instance)
        {
            MinimumFfmpegMajor = AnyFfmpeg,
            PartLength = partLength,
            FirstPictureShift = firstPictureShift,
            FirstPictureProbeShift = probeShift,
            JoinedTimesShift = joinedShift,
        };

    private FfmpegTranscodeVerifier Verifier() => new(_locator, _runner, _fileSystem, NullLogger<FfmpegTranscodeVerifier>.Instance);

    private static async Task WaitUntilAsync(Func<bool> condition, CancellationToken cancellationToken)
    {
        for (var i = 0; i < 300 && !condition(); i++)
        {
            await Task.Delay(100, cancellationToken);
        }
    }

    private async Task CreateSourceAsync(string ffmpeg, string path, int seconds, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var srt = Path.Combine(_temp, $"sub-{seconds}.srt");
        await File.WriteAllTextAsync(srt, "1\n00:00:01,000 --> 00:00:02,000\nZdravo\n", cancellationToken);
        var result = await _runner.RunAsync(
            new ProcessRequest(ffmpeg,
            [
                "-hide_banner", "-nostdin", "-y",
                "-f", "lavfi", "-i", $"testsrc2=size=1280x720:rate=24:duration={seconds}",
                "-f", "lavfi", "-i", $"sine=frequency=440:sample_rate=48000:duration={seconds}",
                "-f", "lavfi", "-i", $"sine=frequency=660:sample_rate=48000:duration={seconds}",
                "-i", srt,
                "-map", "0:v", "-map", "1:a", "-map", "2:a", "-map", "3:s",
                "-c:v", "libx264", "-preset", "ultrafast", "-crf", "18",
                "-c:a:0", "flac", "-c:a:1", "aac", "-b:a:1", "128k", "-c:s", "srt",
                "-metadata:s:a:0", "language=eng", "-metadata:s:a:1", "language=ger", "-metadata:s:s:0", "language=srp",
                path,
            ], _temp, TimeSpan.FromMinutes(2)),
            null,
            cancellationToken);
        result.Succeeded.ShouldBeTrue(result.StandardError);
    }

    /// <summary>Records progress synchronously (Progress&lt;T&gt; would post to a thread pool).</summary>
    private sealed class SyncProgress(List<TranscodeProgress> reports) : IProgress<TranscodeProgress>
    {
        public void Report(TranscodeProgress value)
        {
            lock (reports)
            {
                reports.Add(value);
            }
        }
    }
}
