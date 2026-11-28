using System.Buffers.Binary;
using System.Text;
using Kinorascope.Domain.Transcoding;
using Kinorascope.Infrastructure.Media.Transcoding;
using Shouldly;
using Xunit;

namespace Kinorascope.Infrastructure.Tests.Media;

/// <summary>
/// GoPro clips in the encoder: the probe finds the telemetry and timecode tracks (a recorded FFprobe answer of a real
/// HERO11 Black clip), the reader takes the camera's settings and the GPS time out of the MP4 (a synthetic file built here), the telemetry
/// is copied into its own file, mkvmerge attaches it with the date and the tags, and the verifier checks both.
/// </summary>
public sealed class GoProTests
{
    private const string Clip = @"D:\Clips\2026-03-13 Lake trip\GX010001.MP4";

    private static TranscodeSource Parse() =>
        TranscodeSourceParser.Parse(Clip, 335_000_000, File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Samples", "ffprobe", "gopro-hero11-2160p-streams.json")), null);

    private static TranscodePlan Plan(TranscodeSource? source = null) =>
        TranscodePlanner.Plan(source ?? Parse(), TranscodeSettings.Default with { Encoder = VideoEncoder.SvtAv1, Quality = 48, Audio = AudioHandling.KeepAll },
            new HdrCapabilities(false, false, true)).Value;

    [Fact]
    public void The_probe_finds_the_telemetry_and_timecode_tracks_the_cameras_clock_and_the_timecode()
    {
        var source = Parse();

        source.Kind.ShouldBe(EncodeSourceKind.GoPro);
        source.GoPro!.TelemetryIndex.ShouldBe(3);
        source.GoPro.TimecodeIndex.ShouldBe(2);
        source.GoPro.CameraTimeUtc.ShouldBe(new DateTime(2026, 3, 11, 21, 8, 21, DateTimeKind.Utc));
        source.GoPro.Timecode.ShouldBe("22:07:01:17");
        source.GoPro.Camera!.Firmware.ShouldBe("H22.01.02.32.00");
        source.Audio.Single().Codec.ShouldBe("aac");
        source.Tracks.ShouldAllBe(track => track.Kind != TrackKind.Subtitle);
    }

    [Fact]
    public void The_reader_takes_the_camera_its_time_zone_and_the_first_gps_time_less_its_place_in_the_clip()
    {
        var path = Path.Combine(Path.GetTempPath(), $"gopro-{Guid.NewGuid():N}.mp4");
        try
        {
            File.WriteAllBytes(path, SyntheticClip());
            var read = GoProMetadataReader.Read(path, new GoProRecording(3, 2, new DateTime(2024, 7, 15, 12, 41, 25, DateTimeKind.Utc)));

            read.Camera.ShouldBe(new GoProCamera("HERO11 Black", "H22.01.02.32.00", "Linear", true, true, "NATURAL", "HIGH", "AUTO", "STANDARD"));
            read.TimeZoneMinutes.ShouldBe(60);

            // The first sample has only the receiver's own start (7 March 2021); the second, 1.001 s into the clip, the satellites' time.
            read.GpsTimeUtc.ShouldBe(new DateTime(2024, 9, 14, 13, 6, 56, 600, DateTimeKind.Utc).AddSeconds(-1.001));
        }
        finally
        {
            File.Delete(path); // the test's own file
        }
    }

    [Fact]
    public void The_gps_time_is_read_from_gpsu_or_from_the_first_gps9_record()
    {
        GoProMetadataReader.GpsTime(Strm(Klv("GPSU", 'U', 16, 1, Ascii("240914130655.600")))).ShouldBe(new DateTime(2024, 9, 14, 13, 6, 55, 600, DateTimeKind.Utc));

        var days = (new DateTime(2024, 9, 14) - new DateTime(2000, 1, 1)).Days;
        var record = new byte[32];
        BinaryPrimitives.WriteInt32BigEndian(record.AsSpan(20), days);
        BinaryPrimitives.WriteInt32BigEndian(record.AsSpan(24), ((((13 * 60) + 6) * 60) + 55) * 1000 + 600);
        GoProMetadataReader.GpsTime(Strm(Klv("GPS9", '?', 32, 1, record))).ShouldBe(new DateTime(2024, 9, 14, 13, 6, 55, 600, DateTimeKind.Utc));

        GoProMetadataReader.GpsTime(Strm(Klv("ACCL", 's', 6, 1, new byte[6]))).ShouldBeNull();
    }

    [Fact]
    public void The_telemetry_and_timecode_are_copied_into_a_quicktime_file_of_their_own()
    {
        var args = FfmpegTranscodeCommandBuilder.BuildTelemetry(Plan(), "telemetry.mov").ToList();

        args[args.IndexOf("-i") + 1].ShouldBe(Clip);
        args.Skip(args.IndexOf("-i") + 2).ShouldBe(["-map", "0:3", "-map", "0:2", "-c", "copy", "-copy_unknown", "-map_metadata", "0", "-f", "mov", "telemetry.mov"]);
    }

    [Fact]
    public void Mkvmerge_gives_the_file_the_recording_date_the_tags_and_the_telemetry_attachment()
    {
        var plan = Plan();
        var args = MkvMergeCommandBuilder.Build(plan, "video.mkv", false, [.. plan.Tracks.Kept.Select(TrackFile.For)], "out.partial.mkv").ToList();

        // The camera's clock said 11 March, the folder 13 March: the folder's day, at noon UTC for the file's date.
        args[args.IndexOf("--date") + 1].ShouldBe("2026-03-13T12:00:00Z");
        args[args.IndexOf("--global-tags") + 1].ShouldBe(MkvMergeCommandBuilder.TagsFile);
        args[^8..].ShouldBe(["--attachment-name", "GoPro telemetry.mov", "--attachment-mime-type", "video/quicktime",
            "--attachment-description", GoProPolicy.TelemetryAttachmentDescription, "--attach-file", MkvMergeCommandBuilder.TelemetryFile]);
        args.ShouldNotContain(Clip); // an MP4 without chapters gives nothing else

        var xml = MkvMergeCommandBuilder.TagsXml(plan.GoPro!);
        xml.ShouldStartWith("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
        xml.ShouldContain("<TargetTypeValue>50</TargetTypeValue>");
        xml.ShouldContain("<Name>DATE_RECORDED</Name>");
        xml.ShouldContain("<String>2026-03-13</String>");
        xml.ShouldContain("<String>22:07:01:17</String>");

        // A film keeps none of it.
        var film = MkvMergeCommandBuilder.Build(Plan(plan.Source with { GoPro = null }), "video.mkv", false, [], "out.partial.mkv");
        film.ShouldNotContain("--date");
        film.ShouldNotContain("--attach-file");
    }

    [Fact]
    public void The_verifier_checks_the_attachment_and_the_recording_date_of_a_gopro_encode()
    {
        var plan = Plan();
        var checks = new List<string>();
        var warnings = new List<string>();
        const string output = """
            {"streams":[{"index":0,"codec_type":"video"},{"index":2,"codec_type":"attachment","tags":{"filename":"GoPro telemetry.mov","mimetype":"video/quicktime"}}],
             "format":{"tags":{"DATE_RECORDED":"2026-03-13","CAMERA_FIRMWARE":"H22.01.02.32.00"}}}
            """;
        FfmpegTranscodeVerifier.CompareGoPro(plan, output, checks, warnings);
        warnings.ShouldBeEmpty();
        checks.ShouldBe(["GoPro telemetry attached", "recorded 2026-03-13 (folder name)"]);

        checks.Clear();
        FfmpegTranscodeVerifier.CompareGoPro(plan, """{"streams":[],"format":{}}""", checks, warnings);
        warnings.ShouldBe(["the GoPro telemetry is not attached", "the recording date is missing instead of 2026-03-13"]);

        warnings.Clear();
        FfmpegTranscodeVerifier.CompareGoPro(Plan(plan.Source with { GoPro = null }), "{}", checks, warnings);
        warnings.ShouldBeEmpty();
    }

    [Fact]
    public void Vmaf_pairs_the_frames_on_one_time_base_with_the_same_model_in_the_analysis_and_the_verification()
    {
        // An MP4 keeps 1001/30000 s, Matroska rounds to milliseconds: numbered in their own time bases the frames sat a frame apart
        // (a real a clip: VMAF 61.5 instead of 99.96). The 2160p clip is measured with the 4K model in both.
        var graph = FfmpegSegmentEncoder.VmafFilter(Plan());

        graph.ShouldBe("[0:v]settb=AVTB,setpts=N/FRAME_RATE/TB,format=yuv420p10le[d];[1:v]settb=AVTB,setpts=N/FRAME_RATE/TB,format=yuv420p10le[r];" +
                       "[d][r]libvmaf=model=version=vmaf_4k_v0.6.1");
    }

    [Fact]
    public void A_4k_gopro_clip_is_measured_with_the_4k_model_and_as_watched_on_a_1080p_screen_and_the_weaker_counts()
    {
        // The user's forest clip: the 4K model took AV1 60 (96.1; 89.4 on a 1080p screen), their eye wanted 58 (98.3 / 95.3).
        var plan = Plan();
        FfmpegSegmentEncoder.MeasuresOnScreenToo(plan).ShouldBeTrue();
        var dual = FfmpegSegmentEncoder.Vmaf(plan, "6", "try-1-vmaf.json");

        dual.Logs.ShouldBe(["try-1-vmaf.json", "try-1-vmaf-1080p.json"]);
        dual.Arguments[0].ShouldBe("-filter_complex");
        dual.Arguments[1].ShouldContain("split=2[d][e]");
        dual.Arguments[1].ShouldContain("scale=w=1920:h=1080:force_original_aspect_ratio=decrease:force_divisible_by=2:flags=bicubic");
        dual.Arguments[1].ShouldContain("[d][r]libvmaf=model=version=vmaf_4k_v0.6.1:n_threads=6:log_fmt=json:log_path=try-1-vmaf.json[k]");
        dual.Arguments[1].ShouldContain("[ds][rs]libvmaf=model=version=vmaf_v0.6.1:n_threads=6:log_fmt=json:log_path=try-1-vmaf-1080p.json[h]");
        dual.Arguments.Skip(2).ShouldBe(["-map", "[k]", "-f", "null", "-", "-map", "[h]", "-f", "null", "-"]);

        // A film — and a GoPro clip below 4K — is measured once.
        var film = FfmpegSegmentEncoder.Vmaf(Plan(plan.Source with { GoPro = null }), "6", "vmaf-1.json");
        film.Logs.ShouldBe(["vmaf-1.json"]);
        film.Arguments.ShouldBe(["-lavfi", FfmpegSegmentEncoder.VmafFilter(plan) + ":n_threads=6:log_fmt=json:log_path=vmaf-1.json", "-f", "null", "-"]);
        FfmpegSegmentEncoder.MeasuresOnScreenToo(Plan(plan.Source with { Video = plan.Source.Video with { Width = 1920, Height = 1080 } })).ShouldBeFalse();

        // The weaker measurement counts, with its own 1 % low and frames.
        var weaker = FfmpegSegmentEncoder.Weaker([(96.13, 80.0, [96.0]), (89.43, 70.0, [89.0]), (null, null, [])]);
        (weaker.Mean, weaker.Low, weaker.Frames.Single()).ShouldBe((89.43, 70.0, 89.0));
        FfmpegSegmentEncoder.Weaker([]).Mean.ShouldBeNull();
    }

    [Fact]
    public void A_vmaf_measurement_has_a_time_limit_by_the_length_measured()
    {
        // The fixed ten minutes stopped the whole-clip verification of two 4K clips of 90 and 105 s, throttled at night).
        FfmpegSegmentEncoder.VmafTimeout(TimeSpan.FromSeconds(10)).ShouldBe(TimeSpan.FromMinutes(10));
        FfmpegSegmentEncoder.VmafTimeout(TimeSpan.FromSeconds(91)).ShouldBe(TimeSpan.FromSeconds(91 * 30));
        FfmpegSegmentEncoder.VmafTimeout(TimeSpan.FromSeconds(121)).ShouldBe(TimeSpan.FromSeconds(121 * 30));
        FfmpegSegmentEncoder.VmafTimeout(TimeSpan.Zero).ShouldBe(TimeSpan.FromMinutes(10));
    }

    [Fact]
    public void A_failed_vmaf_measurement_logs_what_ffmpeg_said_last()
    {
        // An analysis sample failed with exit code 1 and only "no error output" in the log: the last lines say why, not the first.
        FfmpegSegmentEncoder.LastLines(string.Empty).ShouldBe("no error output");
        FfmpegSegmentEncoder.LastLines("  \r\n \n").ShouldBe("no error output");
        var stderr = string.Join("\r\n", Enumerable.Range(1, 12).Select(line => $"line {line}"));
        FfmpegSegmentEncoder.LastLines(stderr).ShouldBe("line 5 | line 6 | line 7 | line 8 | line 9 | line 10 | line 11 | line 12");
        FfmpegSegmentEncoder.LastLines(stderr, 2).ShouldBe("line 11 | line 12");
    }

    [Fact]
    public void A_clip_that_does_not_pay_off_has_its_video_copied_and_verified_picture_by_picture()
    {
        // "just repackage it into an MKV" — measured on a clip: every decoded frame the source's (the same MD5), full range kept.
        var plan = TranscodePlanner.Plan(Parse(), TranscodeSettings.Default with { Encoder = VideoEncoder.SvtAv1, Quality = 48, Audio = AudioHandling.KeepAll, CopyVideo = true },
            new HdrCapabilities(false, false, true)).Value;
        var args = FfmpegTranscodeCommandBuilder.Build(plan, new TranscodePaths(Clip, "video.mkv", null, null), TranscodePass.Single).ToList();

        args.ShouldContain("copy");
        args.ShouldNotContain("-c:v");
        args.ShouldNotContain("libsvtav1");
        args[^3..].ShouldBe(["-f", "matroska", "video.mkv"]);

        // The verification expects the source's codec, and compares the streams' hashes instead of VMAF.
        var checks = new List<string>();
        var warnings = new List<string>();
        FfmpegTranscodeVerifier.CompareStreams(plan, plan.Source, null, checks, warnings);
        checks.ShouldContain(check => check.StartsWith("video HEVC 3840×2160", StringComparison.Ordinal));
        FfmpegTranscodeVerifier.StreamHash("0,v,MD5=c17888435e4cfec6eb87beb88b961c48\r\n").ShouldBe("c17888435e4cfec6eb87beb88b961c48");
        FfmpegTranscodeVerifier.StreamHash(string.Empty).ShouldBeNull();
    }

    [Fact]
    public void The_hilight_marks_become_chapters_and_an_upright_clip_is_expected_turned_when_encoded_and_rotated_when_copied()
    {
        // a trip a clip lost its two HiLight marks (mkvmerge does not read them), a clip was held upright
        // (3840×2160 turned by 90°) and its encode, turned upright by FFmpeg (2160×3840), was checked against the source's size.
        var sample = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Samples", "ffprobe", "gopro-hero11-2160p-streams.json")))!;
        sample["chapters"] = System.Text.Json.Nodes.JsonNode.Parse("""
            [{"id":0,"time_base":"1/1000","start":32465,"start_time":"32.465000","end":35335,"end_time":"35.335000","tags":{}},
             {"id":1,"time_base":"1/1000","start":35335,"start_time":"35.335000","end":39239,"end_time":"39.239000","tags":{}}]
            """);
        sample["streams"]![0]!["side_data_list"] = System.Text.Json.Nodes.JsonNode.Parse("""[{"side_data_type":"Display Matrix","rotation":-90}]""");
        var source = TranscodeSourceParser.Parse(Clip, 335_000_000, sample.ToJsonString(), null);

        source.GoPro!.HiLights.ShouldBe([TimeSpan.FromSeconds(32.465), TimeSpan.FromSeconds(35.335)]);
        (source.ChapterCount, source.Rotation, source.IsTurnedSideways).ShouldBe((2, -90, true));
        Parse().Rotation.ShouldBe(0);

        // The marks go in as their own chapters file; the MP4 itself is not read for chapters.
        var plan = Plan(source);
        var args = MkvMergeCommandBuilder.Build(plan, "video.mkv", false, [.. plan.Tracks.Kept.Select(TrackFile.For)], "out.partial.mkv").ToList();
        args[args.IndexOf("--chapters") + 1].ShouldBe(MkvMergeCommandBuilder.ChaptersFile);
        args.ShouldNotContain(Clip);
        var xml = MkvMergeCommandBuilder.ChaptersXml(plan.GoPro!);
        xml.ShouldContain("<ChapterTimeStart>00:00:32.465000000</ChapterTimeStart>");
        xml.ShouldContain("<ChapterString>HiLight 2</ChapterString>");
        MkvMergeCommandBuilder.Build(Plan(), "video.mkv", false, [], "out.partial.mkv").ShouldNotContain("--chapters");

        // Encoded, the picture is upright: width and height swapped, no rotation.
        var checks = new List<string>();
        var warnings = new List<string>();
        var upright = source with { Video = source.Video with { Codec = "av1", Width = 2160, Height = 3840 }, Rotation = 0 };
        FfmpegTranscodeVerifier.CompareStreams(plan, upright, null, checks, warnings);
        warnings.ShouldBeEmpty();
        checks.ShouldContain(check => check.Contains("2160×3840", StringComparison.Ordinal) && check.Contains("turned upright from 3840×2160", StringComparison.Ordinal));
        FfmpegTranscodeVerifier.CompareStreams(plan, upright with { Video = upright.Video with { Width = 3840, Height = 2160 } }, null, [], warnings);
        warnings.ShouldContain(warning => warning.Contains("expected AV1 2160×3840", StringComparison.Ordinal));

        // Copied, the video keeps its size and its rotation (measured: FFmpeg's MKV and mkvmerge keep the display matrix).
        var copy = TranscodePlanner.Plan(source, TranscodeSettings.Default with { Encoder = VideoEncoder.SvtAv1, Quality = 48, Audio = AudioHandling.KeepAll, CopyVideo = true },
            new HdrCapabilities(false, false, true)).Value;
        warnings.Clear();
        FfmpegTranscodeVerifier.CompareStreams(copy, source, null, checks, warnings);
        warnings.ShouldBeEmpty();
        checks.ShouldContain("rotation -90° kept");
        FfmpegTranscodeVerifier.CompareStreams(copy, source with { Rotation = 0 }, null, checks, warnings);
        warnings.ShouldBe(["rotation 0° instead of -90°"]);
    }

    /// <summary>A minimal GoPro-like MP4: ftyp, mdat with two telemetry samples, moov with the user data's GPMF, a video track and the telemetry track.</summary>
    private static byte[] SyntheticClip()
    {
        var settings = Concat(
            Nest("DEVC", Klv("DVNM", 'c', 1, 15, Ascii("Global Settings")), Klv("FMWR", 'c', 1, 15, Ascii("H22.01.02.32.00")), Klv("MINF", 'c', 1, 12, Ascii("HERO11 Black")),
                Klv("PRTN", 'c', 1, 1, Ascii("Y")), Klv("PTWB", 'c', 1, 4, Ascii("AUTO")), Klv("PTSH", 'c', 1, 4, Ascii("HIGH")), Klv("PTCL", 'c', 1, 7, Ascii("NATURAL")),
                Klv("EISE", 'c', 1, 1, Ascii("Y")), Klv("BITR", 'c', 1, 8, Ascii("STANDARD")), Klv("TZON", 's', 2, 1, I16(60))),
            Nest("DEVC", Klv("DVNM", 'c', 1, 9, Ascii("Large FOV")), Klv("VFOV", 'c', 1, 1, Ascii("L"))));
        var first = Strm(Klv("GPSF", 'L', 4, 1, U32(0)), Klv("GPSU", 'U', 16, 1, Ascii("210307000003.100")));
        var second = Strm(Klv("GPSF", 'L', 4, 1, U32(0)), Klv("GPSU", 'U', 16, 1, Ascii("240914130656.600")));

        var ftyp = Box("ftyp", Ascii("mp41"), U32(0), Ascii("mp41"));
        var mdat = Box("mdat", first, second);
        var chunk = (uint)(ftyp.Length + 8);
        var video = Box("trak", Box("mdia", Full("mdhd", U32(0), U32(0), U32(30000), U32(0), new byte[4]),
            Box("minf", Box("stbl", Full("stsd", U32(1), Box("hvc1", new byte[8]))))));
        var telemetry = Box("trak", Box("mdia",
            Full("mdhd", U32(0), U32(0), U32(1000), U32(2002), new byte[4]),
            Full("hdlr", U32(0), Ascii("meta"), new byte[12], Ascii("GoPro MET\0")),
            Box("minf", Box("stbl",
                Full("stsd", U32(1), Box("gpmd", new byte[8])),
                Full("stts", U32(1), U32(2), U32(1001)),
                Full("stsc", U32(1), U32(1), U32(2), U32(1)),
                Full("stsz", U32(0), U32(2), U32((uint)first.Length), U32((uint)second.Length)),
                Full("stco", U32(1), U32(chunk))))));
        var moov = Box("moov", Box("udta", Box("FIRM", Ascii("H22.01.02.32.00")), Box("GPMF", settings)), video, telemetry);
        return Concat(ftyp, mdat, moov);
    }

    private static byte[] Strm(params byte[][] items) => Nest("DEVC", Nest("STRM", items));

    private static byte[] Nest(string key, params byte[][] items) => Klv(key, '\0', 1, Concat(items).Length, Concat(items));

    private static byte[] Klv(string key, char type, int size, int repeat, byte[] data)
    {
        var length = size * repeat;
        var item = new byte[8 + ((length + 3) & ~3)];
        Ascii(key).CopyTo(item, 0);
        item[4] = (byte)type;
        item[5] = (byte)size;
        BinaryPrimitives.WriteUInt16BigEndian(item.AsSpan(6), (ushort)repeat);
        data.AsSpan(0, Math.Min(length, data.Length)).CopyTo(item.AsSpan(8));
        return item;
    }

    private static byte[] Box(string type, params byte[][] parts)
    {
        var body = Concat(parts);
        var box = new byte[8 + body.Length];
        BinaryPrimitives.WriteUInt32BigEndian(box, (uint)box.Length);
        Ascii(type).CopyTo(box, 4);
        body.CopyTo(box, 8);
        return box;
    }

    private static byte[] Full(string type, params byte[][] parts) => Box(type, [U32(0), .. parts]);

    private static byte[] Concat(params byte[][] parts) => [.. parts.SelectMany(part => part)];

    private static byte[] Ascii(string text) => Encoding.ASCII.GetBytes(text);

    private static byte[] U32(uint value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        return bytes;
    }

    private static byte[] I16(short value)
    {
        var bytes = new byte[2];
        BinaryPrimitives.WriteInt16BigEndian(bytes, value);
        return bytes;
    }
}
