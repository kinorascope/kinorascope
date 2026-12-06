using Microsoft.Extensions.Logging.Abstractions;
using Kinorascope.Application.Settings;
using Kinorascope.Application.Transcoding;
using Kinorascope.Domain.Catalog;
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
/// Re-encoding adapters without running FFmpeg: source parsing on a recorded FFprobe answer of a real 2160p HDR10 film
/// (TrueHD Atmos, AC-3, four E-AC-3 7.1 dubs, 14 PGS subtitles, 16 chapters, Matroska statistics tags), the command builder,
/// the progress parser, the stream comparison of the verifier and the helper-tool release parsers.
/// </summary>
public sealed class TranscodeCommandTests
{
    private const string Source = @"D:\Movies HD\Heroverse\Mister Lumen (2016)\Mister Lumen (2016).mkv";

    private static TranscodeSource Parse() =>
        TranscodeSourceParser.Parse(
            Source,
            21_840_000_000,
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Samples", "ffprobe", "uhd-2160p-hdr10-streams.json")),
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Samples", "ffprobe", "uhd-2160p-hdr10-frame.json")));

    private static TranscodePlan Plan(TranscodeSettings? settings = null, HdrCapabilities? capabilities = null, TranscodeSource? source = null) =>
        TranscodePlanner.Plan(source ?? Parse(), settings ?? TranscodeSettings.Default with { Quality = 23 }, capabilities ?? new HdrCapabilities(false, false, true)).Value;

    private static TranscodePaths Paths(TranscodePlan plan) =>
        new(Source, @"I:\Encodes\Heroverse\Mister Lumen (2016)\Mister Lumen (2016) [x265].partial.mkv",
            plan.IsTwoPass ? @"F:\KinorascopeData\temp\encode\x\x265-stats.log" : null, plan.Hdr.Mode == HdrMode.KeepHdr10Plus ? "hdr10plus.json" : null);

    private static List<string> Build(TranscodePlan plan, TranscodePass pass = TranscodePass.Single, TranscodeCut? cut = null) =>
        [.. FfmpegTranscodeCommandBuilder.Build(plan, Paths(plan), pass, cut)];

    private static string After(List<string> args, string option) => args[args.IndexOf(option) + 1];

    [Fact]
    public void The_first_picture_of_a_part_is_read_from_the_log_and_nothing_else_is()
    {
        FfmpegTranscodeCommandBuilder.ParseFirstPicture("[Parsed_showinfo_2 @ 000001f0] [info] n:   0 pts:     22 pts_time:0.022   duration:     42 duration_time:0.042").ShouldBe(0.022);
        FfmpegTranscodeCommandBuilder.ParseFirstPicture("[Parsed_showinfo_3 @ 000001f0] [info] n:   0 pts:  30022 pts_time:30.022  duration:     42").ShouldBe(30.022);
        FfmpegTranscodeCommandBuilder.ParseFirstPicture("[Parsed_showinfo_2 @ 000001f0] [info] n:   1 pts:     64 pts_time:0.064").ShouldBeNull();
        FfmpegTranscodeCommandBuilder.ParseFirstPicture("[Parsed_showinfo_2 @ 000001f0] [info] color_range:tv color_space:bt709").ShouldBeNull();
        FfmpegTranscodeCommandBuilder.ParseFirstPicture("frame=    0 fps=0.0 q=0.0 pts_time:1.5").ShouldBeNull();
    }

    [Fact]
    public void The_picture_check_pairs_both_videos_by_number_and_keeps_drive_paths_out_of_the_filter()
    {
        var graph = FfmpegTranscodeVerifier.PictureCompareGraph(2, "picture.log");

        graph.ShouldBe("[0:v:0]scale=160:90:flags=area,format=gray,settb=AVTB,setpts=N/25/TB[encode];[1:2]scale=160:90:flags=area,format=gray,settb=AVTB,setpts=N/25/TB[original];"
            + "[encode][original]psnr=stats_file=picture.log");
    }

    [Fact]
    public void The_psnr_log_gives_one_value_per_frame_and_identical_frames_count_as_the_best()
    {
        FfmpegTranscodeVerifier.ReadPsnrLog(
        [
            "n:1 mse_avg:1.25 mse_y:1.25 psnr_avg:47.16 psnr_y:47.16",
            "n:2 mse_avg:0.00 mse_y:0.00 psnr_avg:inf psnr_y:inf",
            "something else",
            "n:3 mse_avg:900 mse_y:900 psnr_avg:18.59",
        ]).ShouldBe([47.16, 99, 18.59]);
    }

    [Fact]
    public void The_places_that_differ_are_named_and_a_long_list_is_cut()
    {
        static PictureMismatch At(int from, int to) => new(TimeSpan.FromMinutes(from), TimeSpan.FromMinutes(to));

        FfmpegTranscodeVerifier.DescribeMismatches([At(10, 15)]).ShouldBe("0:10:00–0:15:00");
        FfmpegTranscodeVerifier.DescribeMismatches([At(10, 15), At(35, 40), At(75, 85)]).ShouldBe("0:10:00–0:15:00, 0:35:00–0:40:00 and 1:15:00–1:25:00");
        FfmpegTranscodeVerifier.DescribeMismatches([At(1, 2), At(3, 4), At(5, 6), At(7, 8), At(9, 10), At(11, 12)])
            .ShouldBe("0:01:00–0:02:00, 0:03:00–0:04:00, 0:05:00–0:06:00 and 0:07:00–0:08:00 (and 2 more)");
    }

    /// <summary>Splits a run with several outputs into the arguments of each output (after the input).</summary>
    private static List<List<string>> Outputs(List<string> args)
    {
        var outputs = new List<List<string>>();
        var current = new List<string>();
        foreach (var arg in args.Skip(args.IndexOf("-i") + 2))
        {
            current.Add(arg);
            if (current.Count >= 2 && current[^2] == "matroska")
            {
                outputs.Add(current);
                current = [];
            }
        }

        return outputs;
    }

    [Fact]
    public void A_segment_cut_gives_a_packet_without_a_time_one_and_unpacks_the_b_frames_of_mpeg4()
    {
        var hevc = Parse();
        var cut = FfmpegSegmentEncoder.CutArguments(hevc, TimeSpan.FromSeconds(600), TimeSpan.FromSeconds(20), "ref.cutting.mkv").ToList();

        cut.ShouldBe(
        [
            "-hide_banner", "-nostdin", "-y", "-v", "error", "-fflags", "+genpts", "-ss", "600", "-i", Source, "-t", "20", "-map", $"0:{hevc.VideoIndex}", "-c", "copy",
            "-map_metadata", "-1", "-map_chapters", "-1", "ref.cutting.mkv",
        ]);

        // An XviD / DivX AVI: Matroska takes its packed B-frames only unpacked.
        var xvid = hevc with { Video = hevc.Video with { Codec = "mpeg4" } };
        var mpeg4 = FfmpegSegmentEncoder.CutArguments(xvid, TimeSpan.FromSeconds(600), TimeSpan.FromSeconds(20), "ref.cutting.mkv").ToList();
        After(mpeg4, "-bsf:v").ShouldBe("mpeg4_unpack_bframes");
        mpeg4.IndexOf("-bsf:v").ShouldBeGreaterThan(mpeg4.IndexOf("-i"));
    }

    [Fact]
    public void A_sample_key_changes_with_everything_that_changes_what_the_sample_measures()
    {
        // Analyse & suggest uses a measured sample again only for the same piece of the same file, encoded and measured the same way.
        var settings = Substitute.For<ISettingsStore>();
        settings.Current.Returns(new AppSettings());
        var segments = new FfmpegSegmentEncoder(new FfmpegToolLocator(settings, new DataFolderLayout(Path.Combine(Path.GetTempPath(), "mm-sample-key"))),
            new ExternalProcessRunner(NullLogger<ExternalProcessRunner>.Instance), new GuardedFileSystem(new ReadOnlyLibraryGuard(NullLogger<ReadOnlyLibraryGuard>.Instance)),
            settings, NullLogger<FfmpegSegmentEncoder>.Instance);
        var plan = Plan();
        var request = new SegmentRequest(TimeSpan.FromMinutes(10), TimeSpan.FromSeconds(20), @"F:\KinorascopeData\temp\segments\a\suggest");

        var key = segments.SampleKey(plan, request);

        key.Length.ShouldBe(32);
        segments.SampleKey(Plan(TranscodeSettings.Default with { Quality = 23 }), request with { WorkFolder = @"G:\Encodes\other" }).ShouldBe(key);
        segments.SampleKey(Plan(TranscodeSettings.Default with { Quality = 24 }), request).ShouldNotBe(key);
        segments.SampleKey(Plan(TranscodeSettings.Default with { Quality = 23, Preset = X265Preset.Medium }), request).ShouldNotBe(key);
        segments.SampleKey(Plan(TranscodeSettings.Default with { Quality = 23, Encoder = VideoEncoder.SvtAv1 }), request).ShouldNotBe(key);
        segments.SampleKey(plan, request with { Start = TimeSpan.FromMinutes(11) }).ShouldNotBe(key);
        segments.SampleKey(plan, request with { Length = TimeSpan.FromSeconds(10) }).ShouldNotBe(key);
        segments.SampleKey(Plan(source: Parse() with { SizeBytes = 21_840_000_001 }), request).ShouldNotBe(key);
    }

    [Fact]
    public void A_sample_key_changes_with_the_ffmpeg_build_and_not_with_its_folder()
    {
        // A sample measured with another FFmpeg build (other x265 / SVT-AV1 versions) is measured again; a copy of the same build is not.
        var folder = Path.Combine(Path.GetTempPath(), "mm-sample-key-build-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(folder, "a"));
        Directory.CreateDirectory(Path.Combine(folder, "b"));
        try
        {
            var built = new DateTime(2026, 11, 20, 12, 0, 0, DateTimeKind.Utc);
            var first = WriteBuild(Path.Combine(folder, "a", "ffmpeg.exe"), 1000, built);
            var copy = WriteBuild(Path.Combine(folder, "b", "ffmpeg.exe"), 1000, built);
            var newer = WriteBuild(Path.Combine(folder, "ffmpeg.exe"), 1200, built.AddDays(1));

            FfmpegSegmentEncoder.BuildIdentity(copy).ShouldBe(FfmpegSegmentEncoder.BuildIdentity(first));
            FfmpegSegmentEncoder.BuildIdentity(newer).ShouldNotBe(FfmpegSegmentEncoder.BuildIdentity(first));
            FfmpegSegmentEncoder.BuildIdentity(null).ShouldBe("ffmpeg:none");
            FfmpegSegmentEncoder.BuildIdentity(Path.Combine(folder, "missing.exe")).ShouldBe("ffmpeg:none");

            var request = new SegmentRequest(TimeSpan.FromMinutes(10), TimeSpan.FromSeconds(20), @"F:\KinorascopeData\temp\segments\a\suggest");
            KeyWith(first, request).ShouldBe(KeyWith(copy, request));
            KeyWith(newer, request).ShouldNotBe(KeyWith(first, request));
        }
        finally
        {
            Directory.Delete(folder, true);
        }

        static string WriteBuild(string path, int size, DateTime writtenUtc)
        {
            File.WriteAllBytes(path, new byte[size]);
            File.SetLastWriteTimeUtc(path, writtenUtc);
            return path;
        }

        string KeyWith(string ffmpeg, SegmentRequest request)
        {
            var settings = Substitute.For<ISettingsStore>();
            var current = new AppSettings();
            current.MediaTools.FfmpegPath = ffmpeg;
            settings.Current.Returns(current);
            var segments = new FfmpegSegmentEncoder(new FfmpegToolLocator(settings), new ExternalProcessRunner(NullLogger<ExternalProcessRunner>.Instance),
                new GuardedFileSystem(new ReadOnlyLibraryGuard(NullLogger<ReadOnlyLibraryGuard>.Instance)), settings, NullLogger<FfmpegSegmentEncoder>.Instance);
            return segments.SampleKey(Plan(), request);
        }
    }

    [Fact]
    public void The_source_parser_reads_every_track_chapter_statistic_and_the_hdr10_metadata()
    {
        var source = Parse();

        source.VideoIndex.ShouldBe(0);
        source.Video.Codec.ShouldBe("hevc");
        source.Video.HdrFormat.ShouldBe(HdrFormat.Hdr10);
        source.Resolution.ShouldBe(ResolutionClass.Uhd2160);
        source.FrameCount.ShouldNotBeNull().ShouldBeGreaterThan(160_000);
        source.VideoBytes.ShouldNotBeNull().ShouldBeGreaterThan(10_000_000_000);
        source.Audio.Count().ShouldBe(6);
        source.Subtitles.Count().ShouldBe(14);
        source.ChapterCount.ShouldBe(16);
        source.Duration.TotalSeconds.ShouldBe(6898.653, 0.01);

        var atmos = source.Audio.First();
        atmos.Codec.ShouldBe("truehd");
        atmos.HasObjectAudio.ShouldBeTrue();
        atmos.IsLossless.ShouldBeTrue();
        atmos.Channels.ShouldBe(8);
        atmos.IsDefault.ShouldBeTrue();
        atmos.SizeBytes.ShouldNotBeNull().ShouldBeGreaterThan(1_000_000_000);
        atmos.SampleRate.ShouldBe(48_000);
        atmos.BitDepth.ShouldBe(24); // bits_per_raw_sample of the lossless track
        source.Audio.Skip(1).First().BitDepth.ShouldBeNull(); // AC-3: bits_per_sample 0 and no raw bits — a lossy format has none
        source.Audio.Select(a => a.LanguageKey).ShouldBe(["eng", "eng", "fre", "spa", "ger", "ita"]);
        source.Subtitles.First().IsBitmapSubtitle.ShouldBeTrue();

        source.Hdr10.ShouldNotBeNull();
        source.Hdr10.MasterDisplay.ShouldBe("G(13250,34500)B(7500,3000)R(34000,16000)WP(15635,16450)L(40000000,50)");
        source.Hdr10.MaxCll.ShouldBe("577,512");
    }

    [Fact]
    public void The_video_is_encoded_alone_with_the_hdr10_signalling_and_every_kept_track_gets_a_file_of_its_own()
    {
        var plan = Plan();
        var args = Build(plan);

        // Stage "video": the video stream alone, its timestamps kept.
        args.ShouldContain("-nostdin");
        args.IndexOf("-progress").ShouldBeGreaterThan(-1);
        After(args, "-i").ShouldBe(Source);
        args.Where((a, i) => i > 0 && args[i - 1] == "-map").ShouldBe(["0:0"]);
        After(args, "-map_metadata").ShouldBe("-1");
        After(args, "-map_chapters").ShouldBe("-1");
        After(args, "-c:v:0").ShouldBe("libx265");
        After(args, "-crf:v:0").ShouldBe("23");
        After(args, "-pix_fmt:v:0").ShouldBe("yuv420p10le");
        After(args, "-color_trc:v:0").ShouldBe("smpte2084");
        After(args, "-fps_mode:v:0").ShouldBe("passthrough");
        args.ShouldNotContain("-dolbyvision:v:0");
        args.ShouldContain("NUMBER_OF_BYTES-eng="); // stale statistics of the re-encoded stream are cleared

        var x265 = After(args, "-x265-params:v:0");
        x265.ShouldContain("hdr10-opt=1");
        x265.ShouldContain("master-display=G(13250,34500)B(7500,3000)R(34000,16000)WP(15635,16450)L(40000000,50)");
        x265.ShouldContain("max-cll=577,512");
        x265.ShouldNotContain("aq-mode=3");

        // Stages "audio" and "subtitles": one read of the source, one Matroska file per track.
        var audio = plan.Tracks.Kept.Where(t => t.Track.Kind == TrackKind.Audio).Select(TrackFile.For).ToList();
        var outputs = Outputs(FfmpegTranscodeCommandBuilder.BuildTracks(plan, audio).ToList());
        outputs.Count.ShouldBe(6);
        outputs.Select(o => o[^1]).ShouldBe(["audio-01.mka", "audio-02.mka", "audio-03.mka", "audio-04.mka", "audio-05.mka", "audio-06.mka"]);
        outputs.ShouldAllBe(o => o.Contains("-map_chapters") && o[o.Count - 2] == "matroska");

        // TrueHD Atmos → AC-3 640k 5.1 (warning), AC-3 640k copied, E-AC-3 1024k 7.1 dubs → AC-3 640k 5.1.
        After(outputs[0], "-map").ShouldBe("0:1");
        After(outputs[0], "-c:a:0").ShouldBe("ac3");
        After(outputs[0], "-b:a:0").ShouldBe("640k");
        After(outputs[0], "-ac:a:0").ShouldBe("6");
        outputs[0].ShouldContain("title=AC-3 5.1");
        outputs[0].ShouldContain("NUMBER_OF_BYTES-eng=");
        outputs[1].ShouldNotContain("-c:a:0");
        After(outputs[2], "-c:a:0").ShouldBe("ac3");
        plan.Notes.ShouldContain(note => note.Contains("Atmos", StringComparison.Ordinal));

        var subtitles = plan.Tracks.Kept.Where(t => t.Track.Kind == TrackKind.Subtitle).Select(TrackFile.For).ToList();
        var subtitleOutputs = Outputs(FfmpegTranscodeCommandBuilder.BuildTracks(plan, subtitles).ToList());
        subtitleOutputs.Count.ShouldBe(14);
        subtitleOutputs[0][^1].ShouldBe("subtitles-07.mks");
        subtitleOutputs.ShouldAllBe(o => !o.Contains("-c:s:0"));
    }

    [Fact]
    public void Mkvmerge_puts_the_video_the_tracks_and_the_sources_chapters_and_attachments_together()
    {
        var plan = Plan(TranscodeSettings.Default with { ExcludedAudioLanguages = ["fre", "spa", "ger", "ita"], ExcludedSubtitleLanguages = ["fre", "spa", "ger", "ita", "jpn", "nor", "swe"] });
        var tracks = plan.Tracks.Kept.Select(TrackFile.For).ToList();
        var args = MkvMergeCommandBuilder.Build(plan, "video.mkv", false, tracks, @"G:\Encodes\Mister Lumen (2016) [x265].partial.mkv").ToList();

        args[..3].ShouldBe(["--gui-mode", "--output", @"G:\Encodes\Mister Lumen (2016) [x265].partial.mkv"]);
        args[3].ShouldBe("video.mkv");
        args.Where(a => a.EndsWith(".mka", StringComparison.Ordinal) || a.EndsWith(".mks", StringComparison.Ordinal)).ShouldBe(["audio-01.mka", "audio-02.mka", "subtitles-07.mks"]);

        // The default flags come from the plan (the TrueHD track the source marks, one per kind); the source gives chapters, attachments
        // and tags only. A film's own choice moves the flag.
        args[args.IndexOf("audio-01.mka") - 3].ShouldBe("0:1");
        args[args.IndexOf("audio-02.mka") - 3].ShouldBe("0:0");
        var chosen = Plan(plan.Settings with { DefaultAudioTrack = 2, DefaultSubtitleTrack = TranscodeSettings.NoTrack });
        var chosenArgs = MkvMergeCommandBuilder.Build(chosen, "video.mkv", false, [.. chosen.Tracks.Kept.Select(TrackFile.For)], "out.partial.mkv").ToList();
        chosenArgs[chosenArgs.IndexOf("audio-01.mka") - 3].ShouldBe("0:0");
        chosenArgs[chosenArgs.IndexOf("audio-02.mka") - 3].ShouldBe("0:1");
        chosenArgs[chosenArgs.IndexOf("subtitles-07.mks") - 3].ShouldBe("0:0");
        args[^6..].ShouldBe(["--no-video", "--no-audio", "--no-subtitles", "--no-buttons", "--no-track-tags", Source]);
        args.ShouldNotContain("--default-duration");

        // The raw HEVC of a Dolby Vision profile 7 conversion gets every frame's own time from the timestamp file (2026-11-24) — no
        // fixed frame duration, no offset (it is in the file's times); mkvpropedit then writes the frame rate into the header.
        var exact = MkvMergeCommandBuilder.Build(plan, "dv.hevc", true, tracks, "out.partial.mkv", MkvMergeCommandBuilder.VideoTimestampsFile).ToList();
        exact[exact.IndexOf("dv.hevc") - 2].ShouldBe("--timestamps");
        exact[exact.IndexOf("dv.hevc") - 1].ShouldBe("0:video-timestamps.txt");
        exact.ShouldNotContain("--default-duration");
        exact.ShouldNotContain("--sync");
        MkvMergeCommandBuilder.DefaultDuration("out.partial.mkv", plan.Source.Timing).ShouldBe(["out.partial.mkv", "--edit", "track:v1", "--set", "default-duration=41708333"]);
        MkvMergeCommandBuilder.TimestampsV2([0, 0.041708, 3.008, 1234.5]).ShouldBe("# timestamp format v2\n0\n41.708\n3008\n1234500\n");

        // Without mkvpropedit (no timestamp file) it keeps the regular rhythm of the frame rate, as before.
        var raw = MkvMergeCommandBuilder.Build(plan, "dv.hevc", true, tracks, "out.partial.mkv").ToList();
        raw[raw.IndexOf("--default-duration") + 1].ShouldBe("0:24000/1001p");
        raw[raw.IndexOf("dv.hevc") - 1].ShouldBe("0:24000/1001p");

        // An AVI without chapters gives nothing besides its tracks — it is not read again.
        MkvMergeCommandBuilder.TakesExtrasFromSource(plan.Source with { Container = "avi", ChapterCount = 0, AttachmentCount = 0 }).ShouldBeFalse();
        MkvMergeCommandBuilder.TakesExtrasFromSource(plan.Source with { Container = "mov,mp4,m4a,3gp,3g2,mj2", ChapterCount = 3 }).ShouldBeTrue();
    }

    [Fact]
    public void A_part_is_cut_frame_exactly_on_the_real_frame_times_and_the_parts_are_joined_into_the_video()
    {
        var plan = Plan();
        var timing = plan.Source.Timing.ShouldNotBeNull();
        timing.IsConstant.ShouldBeTrue();
        (timing.RateNumerator, timing.RateDenominator).ShouldBe((24000L, 1001L));
        PartPolicy.OnePieceReason(plan).ShouldBeNull();
        var parts = PartPolicy.Split(plan.Source.FrameCount!.Value, timing.FramesPerSecond);
        parts.Count.ShouldBe((int)(plan.Source.FrameCount!.Value / 7193));

        var first = FfmpegTranscodeCommandBuilder.BuildPart(plan, Paths(plan) with { OutputPath = @"I:\data\temp\encode\x\part-0001.mkv" }, parts[0]).ToList();
        first.ShouldNotContain("-ss");
        After(first, "-frames:v:0").ShouldBe("7193");
        var second = FfmpegTranscodeCommandBuilder.BuildPart(plan, Paths(plan) with { OutputPath = @"I:\data\temp\encode\x\part-0002.mkv" }, parts[1]).ToList();
        After(second, "-ss").ShouldBe("299.987188"); // (7193 − 0.5) × 1001 / 24000
        args(second).ShouldBe(["0:0"]);
        After(second, "-map_metadata").ShouldBe("-1");
        After(second, "-c:v:0").ShouldBe("libx265");
        After(second, "-loglevel").ShouldBe("level+verbose");
        second[^1].ShouldEndWith("part-0002.mkv");
        FfmpegTranscodeCommandBuilder.BuildPart(plan, Paths(plan), parts[^1]).ShouldNotContain("-frames:v:0");

        // Placed on the measured frame times (a source missing two frames after its second one): the seek lies
        // half way between the real frames and the part ends where the next one starts.
        var times = Enumerable.Range(0, 7193 * 2 + 50).Select(i => (i < 2 ? i : i + 2) * 1001 / 24000.0).ToList();
        var placed = PartPolicy.Place(PartPolicy.Split(times.Count, timing.FramesPerSecond), times);
        var moved = FfmpegTranscodeCommandBuilder.BuildPart(plan, Paths(plan), placed[1]).ToList();
        After(moved, "-ss").ShouldBe("300.070604"); // 7194.5 × 1001 / 24000: two frame times later than the nominal 299.987188
        placed[0].Duration.ShouldNotBeNull().ShouldBe(7195 * 1001 / 24000.0, 1e-9);

        // Every part after the first reports its first picture; a part that started late is decoded from further back and cut by time.
        const string Report = "split[part][first];[first]select='eq(n\\,0)',showinfo,nullsink;[part]setpts=PTS-STARTPTS";
        After(first, "-filter:v:0").ShouldBe("setpts=PTS-STARTPTS");
        After(second, "-filter:v:0").ShouldBe(Report);
        var runUp = FfmpegTranscodeCommandBuilder.BuildPart(plan, Paths(plan), parts[1], 30).ToList();
        After(runUp, "-ss").ShouldBe("269.987188");
        After(runUp, "-filter:v:0").ShouldBe("trim=start=30," + Report);
        After(runUp, "-frames:v:0").ShouldBe("7193");
        var toTheStart = FfmpegTranscodeCommandBuilder.BuildPart(plan, Paths(plan), parts[1], 1000).ToList();
        After(toTheStart, "-ss").ShouldBe("0");
        After(toTheStart, "-filter:v:0").ShouldBe("trim=start=299.987188," + Report);
        var probe = FfmpegTranscodeCommandBuilder.BuildFirstPictureProbe(plan, 299.987188, 30).ToList();
        After(probe, "-ss").ShouldBe("269.987188");
        After(probe, "-filter:v").ShouldBe("trim=start=30,showinfo");
        After(probe, "-frames:v").ShouldBe("1");

        var join = FfmpegTranscodeCommandBuilder.BuildVideoJoin(plan, "parts.ffconcat", "video.mkv").ToList();
        After(join, "-f").ShouldBe("concat");
        join.ShouldNotContain("-itsoffset");
        join.Count(a => a == "-i").ShouldBe(1);
        args(join).ShouldBe(["0:v:0"]);
        join.ShouldNotContain("libx265");
        join[^1].ShouldBe("video.mkv");
        After(FfmpegTranscodeCommandBuilder.BuildVideoJoin(plan, "parts.ffconcat", "video.mkv", 0.456).ToList(), "-itsoffset").ShouldBe("0.456");

        FfmpegTranscodeCommandBuilder.ConcatList([("part-0001.mkv", 300.091458), ("part-0002.mkv", 4.170833)])
            .ShouldBe("ffconcat version 1.0\nfile 'part-0001.mkv'\nduration 300.091458\nfile 'part-0002.mkv'\nduration 4.170833\n");

        static List<string> args(List<string> all) => [.. all.Where((a, i) => i > 0 && all[i - 1] == "-map")];
    }

    [Fact]
    public void Unticked_languages_and_unticked_tracks_are_not_prepared_and_a_ticked_track_stays()
    {
        var plan = Plan(TranscodeSettings.Default with { ExcludedAudioLanguages = ["fre", "spa", "ger", "ita"], ExcludedSubtitleLanguages = ["fre", "spa", "ger", "ita", "jpn", "nor", "swe"] });
        var args = FfmpegTranscodeCommandBuilder.BuildTracks(plan, [.. plan.Tracks.Kept.Select(TrackFile.For)]).ToList();
        args.Where((a, i) => i > 0 && args[i - 1] == "-map").ShouldBe(["0:1", "0:2", "0:7"]);

        // The user's ticks per track: the second English track out, the German dub in although German is unticked.
        var ticked = Plan(TranscodeSettings.Default with
        {
            ExcludedAudioLanguages = ["fre", "spa", "ger", "ita"],
            TrackChoices = [new TrackChoice(2, TrackAction.Drop), new TrackChoice(5, TrackAction.Keep)],
        });
        ticked.Tracks.Kept.Where(t => t.Track.Kind == TrackKind.Audio).Select(t => (t.Track.Index, t.Action)).ShouldBe([(1, TrackAction.Convert), (5, TrackAction.Convert)]);
        ticked.Tracks.Tracks.Single(t => t.Track.Index == 5).Reason.ShouldStartWith("ticked — ");
    }

    [Fact]
    public void A_target_size_runs_two_passes_with_x265_stats_outside_the_params()
    {
        var plan = Plan(TranscodeSettings.Default with { RateControl = RateControlMode.TargetSize, TargetSizeBytes = 8_000_000_000 });
        plan.IsTwoPass.ShouldBeTrue();
        plan.VideoKbps.ShouldNotBeNull().ShouldBeGreaterThan(2500);

        var first = Build(plan, TranscodePass.First);
        After(first, "-pass").ShouldBe("1");
        After(first, "-x265-stats").ShouldBe(@"F:\KinorascopeData\temp\encode\x\x265-stats.log");
        After(first, "-x265-params:v:0").ShouldContain("slow-firstpass=0");
        After(first, "-x265-params:v:0").ShouldNotContain("stats=");
        first[^1].ShouldBe("NUL");
        first.Count(a => a == "-map").ShouldBe(1);
        first.ShouldNotContain("-crf:v:0");

        var second = Build(plan, TranscodePass.Second);
        After(second, "-pass").ShouldBe("2");
        After(second, "-b:v:0").ShouldBe($"{plan.VideoKbps}k");
        After(second, "-x265-params:v:0").ShouldNotContain("slow-firstpass");
    }

    [Fact]
    public void Dolby_vision_profile_8_is_kept_with_vbv_and_hdr10_plus_through_the_metadata_file()
    {
        var source = Parse() with { Video = Parse().Video with { HdrFormat = HdrFormat.DolbyVision, DolbyVisionProfile = 8, DolbyVisionBaseLayerCompatibilityId = 1 } };
        var dv = Build(Plan(source: source));
        After(dv, "-dolbyvision:v:0").ShouldBe("1");
        After(dv, "-maxrate:v:0").ShouldBe("40000k");
        After(dv, "-bufsize:v:0").ShouldBe("40000k");

        var fallBack = Build(Plan(TranscodeSettings.Default with { DynamicHdr = DynamicHdrHandling.FallBackToHdr10 }, source: source));
        fallBack.ShouldNotContain("-dolbyvision:v:0");
        fallBack.ShouldNotContain("-maxrate:v:0");

        var hdr10Plus = Parse() with { Video = Parse().Video with { HdrFormat = HdrFormat.Hdr10Plus } };
        var plan = Plan(capabilities: new HdrCapabilities(false, true, true), source: hdr10Plus);
        plan.Hdr.Mode.ShouldBe(HdrMode.KeepHdr10Plus);
        After(Build(plan), "-x265-params:v:0").ShouldContain("dhdr10-info=hdr10plus.json");
    }

    [Fact]
    public void Quick_sync_uses_icq_and_p010_and_a_cut_seeks_before_the_input()
    {
        var qsv = Build(Plan(TranscodeSettings.Default with { Encoder = VideoEncoder.QuickSync, Quality = 18 }));
        After(qsv, "-c:v:0").ShouldBe("hevc_qsv");
        After(qsv, "-global_quality:v:0").ShouldBe("18");
        After(qsv, "-pix_fmt:v:0").ShouldBe("p010le");
        qsv.ShouldNotContain("-x265-params:v:0");

        var cut = Build(Plan(), cut: new TranscodeCut(TimeSpan.FromSeconds(2470.5), TimeSpan.FromSeconds(20)));
        cut.IndexOf("-ss").ShouldBeLessThan(cut.IndexOf("-i"));
        After(cut, "-ss").ShouldBe("2470.5");
        After(cut, "-t").ShouldBe("20");
        After(cut, "-map_chapters").ShouldBe("-1");
    }

    [Fact]
    public void Av1_uses_libsvtav1_with_the_speeds_preset_whole_crf_keyframes_every_10_s_and_no_dolby_vision()
    {
        var av1 = Build(Plan(TranscodeSettings.Default with { Encoder = VideoEncoder.SvtAv1, Quality = 31.6 }));
        After(av1, "-c:v:0").ShouldBe("libsvtav1");
        After(av1, "-preset:v:0").ShouldBe("4");
        After(av1, "-crf:v:0").ShouldBe("32");
        After(av1, "-pix_fmt:v:0").ShouldBe("yuv420p10le");
        After(av1, "-g:v:0").ShouldBe("240"); // 23.976 fps × 10 s
        After(av1, "-dolbyvision:v:0").ShouldBe("0");
        After(av1, "-color_trc:v:0").ShouldBe("smpte2084"); // HDR10 kept
        av1.ShouldNotContain("-x265-params:v:0");
        av1.ShouldNotContain("-tune:v:0");
        av1.ShouldNotContain("-profile:v:0");
        av1.ShouldNotContain("-maxrate:v:0");

        var capped = Build(Plan(TranscodeSettings.Default with
        {
            Encoder = VideoEncoder.SvtAv1, Quality = 30, Preset = X265Preset.Medium, RateControl = RateControlMode.CappedCrf, VbvMaxrateKbps = 20000, VbvBufsizeKbps = 40000, Tune = "grain",
        }));
        After(capped, "-preset:v:0").ShouldBe("6");
        After(capped, "-maxrate:v:0").ShouldBe("20000k");
        After(capped, "-bufsize:v:0").ShouldBe("40000k");
        capped.ShouldNotContain("-tune:v:0");

        // A bitrate is one pass (VBR): no -pass, no statistics file.
        var plan = Plan(TranscodeSettings.Default with { Encoder = VideoEncoder.SvtAv1, RateControl = RateControlMode.Bitrate, VideoBitrateKbps = 9000 });
        plan.IsTwoPass.ShouldBeFalse();
        var vbr = Build(plan);
        After(vbr, "-b:v:0").ShouldBe("9000k");
        vbr.ShouldNotContain("-crf:v:0");
        vbr.ShouldNotContain("-pass");
    }

    [Fact]
    public void The_verifier_expects_av1_from_an_av1_encode()
    {
        var plan = Plan(TranscodeSettings.Default with { Encoder = VideoEncoder.SvtAv1, Quality = 30 });
        var output = plan.Source with { Tracks = [.. plan.Tracks.Kept.Select(t => t.Track with { Codec = t.Action == TrackAction.Convert ? "ac3" : t.Track.Codec })] };

        var warnings = new List<string>();
        FfmpegTranscodeVerifier.CompareStreams(plan, output, string.Empty, [], warnings);
        warnings.ShouldContain(w => w.Contains("expected AV1", StringComparison.Ordinal));

        var checks = new List<string>();
        warnings.Clear();
        FfmpegTranscodeVerifier.CompareStreams(plan, output with { Video = output.Video with { Codec = "av1" } }, string.Empty, checks, warnings);
        warnings.ShouldBeEmpty();
        checks.ShouldContain(c => c.StartsWith("video AV1 3840×", StringComparison.Ordinal));
    }

    [Fact]
    public void The_progress_parser_reports_finished_blocks()
    {
        var parser = new FfmpegProgressParser();
        string[] lines = ["frame=480", "fps=21.37", "stream_0_0_q=28.0", "total_size=3145728", "out_time_us=20020000", "out_time=00:00:20.020000", "speed=0.89x"];
        foreach (var line in lines)
        {
            parser.Feed(line).ShouldBeNull();
        }

        var block = parser.Feed("progress=continue").ShouldNotBeNull();
        block.Frame.ShouldBe(480);
        block.Fps.ShouldBe(21.37);
        block.OutTime.TotalSeconds.ShouldBe(20.02, 0.001);
        block.TotalSize.ShouldBe(3145728);
        block.IsEnd.ShouldBeFalse();
        parser.Feed("out_time_us=N/A").ShouldBeNull();
        parser.Feed("progress=end").ShouldNotBeNull().IsEnd.ShouldBeTrue();
    }

    [Fact]
    public void The_verifier_accepts_a_matching_output_and_reports_every_difference()
    {
        var plan = Plan();
        var source = plan.Source;
        var keptAudio = plan.Tracks.Kept.Where(t => t.Track.Kind == TrackKind.Audio)
            .Select(t => t.Track with { Codec = t.Action == TrackAction.Convert ? "ac3" : t.Track.Codec, IsDefault = t.IsDefault }).ToList();
        var keptSubtitles = plan.Tracks.Kept.Where(t => t.Track.Kind == TrackKind.Subtitle).Select(t => t.Track with { IsDefault = t.IsDefault }).ToList();
        var output = source with { Tracks = [.. keptAudio, .. keptSubtitles], Duration = source.Duration + TimeSpan.FromSeconds(0.2) };

        var checks = new List<string>();
        var warnings = new List<string>();
        FfmpegTranscodeVerifier.CompareStreams(plan, output, string.Empty, checks, warnings);
        warnings.ShouldBeEmpty();
        checks.ShouldContain(c => c.StartsWith("6 audio track(s)", StringComparison.Ordinal));
        checks.ShouldContain("16 chapters");

        var broken = output with
        {
            Duration = source.Duration + TimeSpan.FromSeconds(3),
            ChapterCount = 0,
            Tracks = [keptAudio[0] with { Language = "ger" }, .. keptAudio.Skip(1), .. keptSubtitles.Skip(1)],
            Video = output.Video with { ColorTransfer = "bt709" },
        };
        warnings.Clear();
        FfmpegTranscodeVerifier.CompareStreams(plan, broken, string.Empty, checks, warnings);
        warnings.ShouldContain(w => w.StartsWith("duration differs", StringComparison.Ordinal));
        warnings.ShouldContain(w => w.Contains("language ger instead of eng", StringComparison.Ordinal));
        warnings.ShouldContain("13 subtitle tracks instead of 14");
        warnings.ShouldContain("0 chapters instead of 16");
        warnings.ShouldContain(w => w.StartsWith("HDR signalling is missing", StringComparison.Ordinal));

        // The default flags as planned: the first audio track is the default one, another marked too is a difference.
        keptAudio[0].IsDefault.ShouldBeTrue();
        warnings.Clear();
        FfmpegTranscodeVerifier.CompareStreams(plan, output with { Tracks = [keptAudio[0] with { IsDefault = false }, keptAudio[1] with { IsDefault = true }, .. keptAudio.Skip(2), .. keptSubtitles] },
            string.Empty, checks, warnings);
        warnings.ShouldContain("audio 1: not marked default");
        warnings.ShouldContain("audio 2: marked default although another is chosen");
    }

    [Fact]
    public void The_decode_test_leaves_out_only_the_audio_times_going_back_that_the_source_has_too()
    {
        // A film where 200 such lines made the warning: its source goes back in 4,025 places, the encode in 1,779.
        const string Line = "[null @ 0000016b19563bc0] Application provided invalid, non monotonically increasing dts to muxer in stream 1: 261228792 >= 261228672";

        FfmpegTranscodeVerifier.IsSourceTimeLine(Line, new HashSet<int> { 1 }).ShouldBeTrue();
        FfmpegTranscodeVerifier.IsSourceTimeLine(Line, new HashSet<int> { 2 }).ShouldBeFalse();
        FfmpegTranscodeVerifier.IsSourceTimeLine(Line, new HashSet<int>()).ShouldBeFalse();
        FfmpegTranscodeVerifier.IsSourceTimeLine("[hevc @ 0000020a] Could not find ref with POC 12", new HashSet<int> { 1 }).ShouldBeFalse();

        FfmpegTranscodeVerifier.DescribeAudioTimes(1, 1779, 4025)
            .ShouldBe((true, "audio track 1: its times go back in 1,779 place(s), as the source's do (4,025) — not caused by the encode"));
        FfmpegTranscodeVerifier.DescribeAudioTimes(2, 3, 0).FromSource.ShouldBeFalse();
    }

    [Fact]
    public void The_decode_test_leaves_out_the_video_s_times_only_when_the_source_shows_the_same_frames_twice()
    {
        // Two films of 2026-11-27: the source's last frame has the time of the frame before (decode test: "157375 >= 157375").
        const string Line = "[null @ 0000017087455700] Application provided invalid, non monotonically increasing dts to muxer in stream 0: 157375 >= 157375";
        FfmpegTranscodeVerifier.IsSourceTimeLine(Line, new HashSet<int> { 0 }).ShouldBeTrue();

        FfmpegTranscodeVerifier.DescribeVideoTimes(1, 1)
            .ShouldBe((true, "1 video frame(s) have the time of the frame before, as in the source (1) — not caused by the encode"));
        FfmpegTranscodeVerifier.DescribeVideoTimes(2, 1)
            .ShouldBe((false, "2 video frame(s) have the time of the frame before — shown twice (1 in the source)"));
        FfmpegTranscodeVerifier.DescribeVideoTimes(1, null)
            .ShouldBe((false, "1 video frame(s) have the time of the frame before — shown twice (the source could not be read)"));
    }

    [Fact]
    public void An_xvid_source_s_frames_are_counted_by_its_pictures_not_its_packets()
    {
        // A 720p XviD film (2026-11-27): 213,083 packets, 213,082 pictures — all of them in the encode, and yet "213,082 instead of 213,083".
        var source = Parse();
        FfmpegTranscodeVerifier.IsPackedMpeg4(source with { Video = source.Video with { Codec = "mpeg4" } }).ShouldBeTrue();
        FfmpegTranscodeVerifier.IsPackedMpeg4(source with { Video = source.Video with { Codec = "h264" } }).ShouldBeFalse();
    }

    [Fact]
    public void An_xvid_source_starts_at_its_first_picture_not_at_its_container_s_start()
    {
        FfmpegTranscodeVerifier.ParseFirstPictureTime("0.041708\r\n0.083417\r\n").ShouldBe(0.041708);
        FfmpegTranscodeVerifier.ParseFirstPictureTime("0.041708,\n0.083417,\n").ShouldBe(0.041708);
        FfmpegTranscodeVerifier.ParseFirstPictureTime("N/A\n0.083417\n").ShouldBeNull(); // a first picture without a time says nothing
        FfmpegTranscodeVerifier.ParseFirstPictureTime(string.Empty).ShouldBeNull();
    }

    [Fact]
    public void A_stream_starts_at_the_earliest_of_its_first_packets()
    {
        FfmpegTranscodeVerifier.ParseFirstPacketTime("-0.046440\n0.000000\n0.046440\n").ShouldBe(-0.04644); // an MP4's AAC priming before 0
        FfmpegTranscodeVerifier.ParseFirstPacketTime("0.000000\r\n0.125125\r\n0.041708\r\n").ShouldBe(0); // B-frames: the earliest, not the first
        FfmpegTranscodeVerifier.ParseFirstPacketTime("N/A\nN/A\n0.083417\n0.041708\n").ShouldBe(0.041708);
        FfmpegTranscodeVerifier.ParseFirstPacketTime("0.5,\n").ShouldBe(0.5);
        FfmpegTranscodeVerifier.ParseFirstPacketTime("N/A\n").ShouldBeNull();
        FfmpegTranscodeVerifier.ParseFirstPacketTime(string.Empty).ShouldBeNull();
    }

    [Fact]
    public void The_vmaf_samples_are_chosen_by_frame_number_and_measured_with_the_picture_check()
    {
        // A seek into a Blu-ray m2ts landed seconds late (VMAF 29.0 for an encode whose every picture was the original's, 2026-11-27).
        FfmpegTranscodeVerifier.VmafSampleFrames(166_717, 24000 / 1001.0).ShouldBe(
        [
            new VmafSampleRange(16_671, 240), new VmafSampleRange(50_015, 240), new VmafSampleRange(83_358, 240),
            new VmafSampleRange(116_701, 240), new VmafSampleRange(150_045, 240),
        ]);
        FfmpegTranscodeVerifier.VmafSampleFrames(1000, 25)[^1].ShouldBe(new VmafSampleRange(900, 100)); // cut short at the end
        FfmpegTranscodeVerifier.VmafSampleFrames(0, 25).ShouldBeEmpty();

        var graph = FfmpegTranscodeVerifier.PictureAndVmafGraph(2, "picture.log", [new VmafSampleRange(10, 5), new VmafSampleRange(100, 5)], "format=yuv420p10le", "vmaf_v0.6.1", "6", "vmaf-samples.json");
        graph.ShouldBe(
            "[0:v:0]split=2[e][f];[1:2]split=2[o][p];" +
            "[e]scale=160:90:flags=area,format=gray,settb=AVTB,setpts=N/25/TB[encode];[o]scale=160:90:flags=area,format=gray,settb=AVTB,setpts=N/25/TB[original];" +
            "[encode][original]psnr=stats_file=picture.log[pictures];" +
            @"[f]select='between(n\,10\,14)+between(n\,100\,104)',settb=AVTB,setpts=N/25/TB,format=yuv420p10le[d];" +
            @"[p]select='between(n\,10\,14)+between(n\,100\,104)',settb=AVTB,setpts=N/25/TB,format=yuv420p10le[r];" +
            "[d][r]libvmaf=model=version=vmaf_v0.6.1:n_threads=6:log_fmt=json:log_path=vmaf-samples.json[quality]");
    }

    [Fact]
    public void The_sample_frames_vmaf_is_read_in_order_and_split_into_the_samples_means()
    {
        const string Json = """{"frames":[{"frameNum":1,"metrics":{"vmaf":90.0}},{"frameNum":0,"metrics":{"vmaf":96.0}},{"frameNum":2,"metrics":{"vmaf":80.0}}],"pooled_metrics":{}}""";
        var frames = FfmpegTranscodeVerifier.ReadVmafFrames(Json).ShouldNotBeNull();
        frames.ShouldBe([96.0, 90.0, 80.0]);
        FfmpegTranscodeVerifier.ReadVmafFrames("{\"frames\":[]}").ShouldBeNull();
        FfmpegTranscodeVerifier.ReadVmafFrames("not json").ShouldBeNull();

        FfmpegTranscodeVerifier.SampleMeans(frames, [new VmafSampleRange(0, 2), new VmafSampleRange(50, 1)]).ShouldBe([93.0, 80.0]);
        FfmpegTranscodeVerifier.SampleMeans(frames, [new VmafSampleRange(0, 2), new VmafSampleRange(50, 4), new VmafSampleRange(90, 4)]).ShouldBe([93.0, 80.0]);
    }

    [Fact]
    public void The_verifier_flags_a_dolby_vision_keep_without_rpus_and_a_stale_dv_label()
    {
        var source = Parse() with { Video = Parse().Video with { HdrFormat = HdrFormat.DolbyVision, DolbyVisionProfile = 8, DolbyVisionBaseLayerCompatibilityId = 1 } };
        var plan = Plan(source: source);
        var output = plan.Source with { Tracks = [] };
        var plain = output with { Video = output.Video with { HdrFormat = HdrFormat.Hdr10 } };

        var warnings = new List<string>();
        FfmpegTranscodeVerifier.CompareStreams(plan, plain, string.Empty, [], warnings);
        warnings.ShouldContain(w => w.StartsWith("Dolby Vision was not kept", StringComparison.Ordinal));

        warnings.Clear();
        var checks = new List<string>();
        FfmpegTranscodeVerifier.CompareStreams(plan, output, "\"side_data_type\": \"Dolby Vision RPU Data\"", checks, warnings);
        checks.ShouldContain("Dolby Vision profile 8.1 with RPUs");

        var fallBack = Plan(TranscodeSettings.Default with { DynamicHdr = DynamicHdrHandling.FallBackToHdr10 }, source: source);
        warnings.Clear();
        FfmpegTranscodeVerifier.CompareStreams(fallBack, output, string.Empty, [], warnings);
        warnings.ShouldContain("the output is labelled Dolby Vision although it was not kept");
    }

    [Fact]
    public void Helper_tool_releases_are_read_from_the_official_answers()
    {
        const string GitHub = """
            {"tag_name":"2.3.4","assets":[
              {"name":"libdovi-2.3.4-x86_64-pc-windows-msvc.zip","browser_download_url":"https://github.com/quietvoid/dovi_tool/releases/download/2.3.4/libdovi.zip","size":1},
              {"name":"dovi_tool-2.3.4-x86_64-unknown-linux-musl.tar.gz","browser_download_url":"https://github.com/quietvoid/dovi_tool/releases/download/2.3.4/l.tar.gz","size":2},
              {"name":"dovi_tool-2.3.4-x86_64-pc-windows-msvc.zip","browser_download_url":"https://github.com/quietvoid/dovi_tool/releases/download/2.3.4/dovi_tool-2.3.4-x86_64-pc-windows-msvc.zip","size":2345678,"digest":"sha256:ab12cd34ab12cd34ab12cd34ab12cd34ab12cd34ab12cd34ab12cd34ab12cd34"}]}
            """;
        var release = HelperToolCatalog.ParseGitHubRelease(HelperTool.DoviTool, GitHub, new System.Text.RegularExpressions.Regex(@"^dovi_tool-[0-9.]+-x86_64-pc-windows-msvc\.zip$"), "quietvoid/dovi_tool");
        release.IsSuccess.ShouldBeTrue();
        release.Value.Version.ShouldBe("2.3.4");
        release.Value.Url.AbsoluteUri.ShouldEndWith("dovi_tool-2.3.4-x86_64-pc-windows-msvc.zip");
        release.Value.Sha256.ShouldBe("ab12cd34ab12cd34ab12cd34ab12cd34ab12cd34ab12cd34ab12cd34ab12cd34");
        release.Value.SizeBytes.ShouldBe(2345678);

        HelperToolCatalog.ParseMkvToolNixVersion("<?xml version=\"1.0\"?><mkvtoolnix-releases><latest-source><version>102.0</version><url>x</url></latest-source></mkvtoolnix-releases>")
            .ShouldBe("102.0");
        HelperToolCatalog.FindSha256("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef  mkvtoolnix-64-bit-102.0.zip\nffff  other.7z", "mkvtoolnix-64-bit-102.0.zip")
            .ShouldBe("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef");

        HelperToolLocator.ParseVersion(HelperTool.Ffmpeg, "ffmpeg version 8.1-full_build-www.gyan.dev Copyright (c) 2000-2026").ShouldBe("8.1-full_build-www.gyan.dev");
        HelperToolLocator.ParseVersion(HelperTool.MkvToolNix, "mkvmerge v101.0 ('Shell Of The Divine') 64-bit").ShouldBe("101.0");
        HelperToolLocator.ParseVersion(HelperTool.DoviTool, "dovi_tool 2.3.4").ShouldBe("2.3.4");
    }

    [Fact]
    public void The_film_compare_seeks_each_file_to_the_same_frame_by_its_own_timing()
    {
        // Measured on a concert film (29.97 fps): frame N of both files at (N − 0.5) / fps shows the same picture (PSNR 40–42 dB, the
        // neighbours 33–35 dB), also on a part boundary (frame 98,901).
        var concert = new VideoTiming(2997, 100, true, 0, 0);
        FfmpegSegmentEncoder.FilmSeekArguments(concert, 98_901, 29.97).ShouldBe(["-ss", "3299.983317"]);
        FfmpegSegmentEncoder.FilmSeekArguments(concert, 0, 29.97).ShouldBeEmpty();

        // An original whose video starts after its audio and an encode that starts at 0: the same frame, different seeks.
        var original = new VideoTiming(24000, 1001, true, 0.5, 0.044);
        var encode = new VideoTiming(24000, 1001, true, 0, 0);
        var originalSeek = double.Parse(FfmpegSegmentEncoder.FilmSeekArguments(original, 1000, 23.976)[1], System.Globalization.CultureInfo.InvariantCulture);
        var encodeSeek = double.Parse(FfmpegSegmentEncoder.FilmSeekArguments(encode, 1000, 23.976)[1], System.Globalization.CultureInfo.InvariantCulture);
        (originalSeek - encodeSeek).ShouldBe(0.456, 1e-6);

        // Without a known timing the frame rate is used.
        FfmpegSegmentEncoder.FilmSeekArguments(null, 25, 25).ShouldBe(["-ss", "0.98"]);
    }

    [Fact]
    public void The_difference_image_pairs_both_pictures_by_their_number_on_one_time_base()
    {
        // blend pairs by time and passes the original through while the encode has no frame yet: a GoPro MP4 frame at 16.68 ms and its
        // Matroska encode at 17 ms gave the original itself as the "difference" (a clip.
        var graph = FfmpegSegmentEncoder.DifferenceGraph("[0:v:0]", "[1:v:0]", string.Empty, "zscale,");

        graph.ShouldStartWith("[0:v:0]settb=AVTB,setpts=N,format=yuv444p[a];[1:v:0]settb=AVTB,setpts=N,zscale,format=yuv444p[b];");
        graph.ShouldEndWith("[a][b]blend=all_mode=difference,lutyuv=y=val*4:u=128:v=128,format=rgb24");
        FfmpegSegmentEncoder.DifferenceGraph("[0:v]select=eq(n\\,5),", "[1:v]select=eq(n\\,5),", string.Empty, string.Empty)
            .ShouldStartWith("[0:v]select=eq(n\\,5),settb=AVTB,setpts=N,format=yuv444p[a];");
    }

    [Fact]
    public void The_films_video_is_encoded_on_the_sources_clock_and_a_test_segment_keeps_its_command()
    {
        // The encoder keeps every frame's source time (the concert film: 8 ms off the 24 fps grid from frame 72).
        var plan = Plan();
        var paths = new TranscodePaths(Source, "video.mkv", null, null);
        string[] clock = ["-enc_time_base:v:0", "demux"];
        static bool Has(IReadOnlyList<string> args, string[] pair) => Enumerable.Range(0, args.Count - 1).Any(i => args[i] == pair[0] && args[i + 1] == pair[1]);

        Has(FfmpegTranscodeCommandBuilder.Build(plan, paths, TranscodePass.Single, film: true), clock).ShouldBeTrue();
        Has(FfmpegTranscodeCommandBuilder.BuildPart(plan, paths, PartPolicy.Split(plan.Source.FrameCount!.Value, plan.Source.Timing!.FramesPerSecond)[1]), clock).ShouldBeTrue();
        Has(FfmpegTranscodeCommandBuilder.Build(plan, paths, TranscodePass.Single), clock).ShouldBeFalse("a test segment's samples are stored under its command");
        Has(FfmpegTranscodeCommandBuilder.Build(plan with { Settings = plan.Settings with { CopyVideo = true } }, paths, TranscodePass.Single, film: true), clock).ShouldBeFalse("a copied video is not encoded");
    }

    [Fact]
    public void A_tool_step_that_reads_the_source_through_shows_how_far_it_is_by_the_bytes_read()
    {
        // dovi_tool reading an 83 GB 4K concert (2:20 h) stood at 0 % for 13 minutes; 54.7 GB read = 65.8 % of the film.
        var film = TimeSpan.FromMinutes(140);
        FfmpegTranscoder.ReadPosition(54_722_028_358, 83_121_064_601, film).TotalMinutes.ShouldBe(92.17, 0.01);

        // Never the whole before the tool has ended (it reads its own files and the small RPU too), nothing when nothing is known.
        FfmpegTranscoder.ReadPosition(83_500_000_000, 83_121_064_601, film).ShouldBe(film * 0.999);
        FfmpegTranscoder.ReadPosition(0, 83_121_064_601, film).ShouldBe(TimeSpan.Zero);
        FfmpegTranscoder.ReadPosition(1_000, 0, film).ShouldBe(TimeSpan.Zero);
        FfmpegTranscoder.ReadPosition(1_000, 2_000, TimeSpan.Zero).ShouldBe(TimeSpan.Zero);
    }
}
