using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Transcoding;
using Shouldly;
using Xunit;

namespace Kinorascope.Domain.Tests.Transcoding;

/// <summary>
/// GoPro clips: the recording date (GPS, the camera's clock when it fits the trip, the folder's day), the
/// tags of the encode, the clip measured whole, the CRF ranges and the plan — on a real own clips (HERO11 Black).
/// </summary>
public sealed class GoProPolicyTests
{
    private static DateTime Utc(int year, int month, int day, int hour = 0, int minute = 0, int second = 0) => new(year, month, day, hour, minute, second, DateTimeKind.Utc);

    private static GoProRecording Recording(DateTime? camera, DateTime? gps = null, int? zone = 60) =>
        new(3, 2, camera, "22:07:01:17", gps, zone, new GoProCamera("HERO11 Black", "H22.01.02.32.00", "Linear", true, true, "NATURAL", "HIGH", "AUTO", "STANDARD"));

    [Fact]
    public void The_date_at_the_start_of_the_folder_name_is_the_trip()
    {
        GoProPolicy.FolderDate(@"G:\Videos\GoPro\2026-03-13 Lakes\GX010141.MP4").ShouldBe(new DateOnly(2026, 3, 13));
        GoProPolicy.FolderDate(@"G:\Videos\GoPro\2024-01-01 City\GX010007.MP4").ShouldBe(new DateOnly(2024, 1, 1));
        GoProPolicy.FolderDate(@"G:\Videos\GoPro\City\GX010007.MP4").ShouldBeNull();
        GoProPolicy.FolderDate(@"G:\Videos\GoPro\2024-13-01 Wrong\GX010007.MP4").ShouldBeNull();
    }

    [Fact]
    public void The_cameras_clock_is_used_only_when_it_fits_the_trip_otherwise_the_folders_day()
    {
        // A coast trip: all seven clips claim 11 March 21:08 — the folder says 14 March (the clock was wrong on four of seven trips).
        var coast = GoProPolicy.ShootDate(Recording(Utc(2026, 3, 11, 21, 8, 19)), @"G:\GoPro\2026-03-14 Coast\GX010152.MP4")!;
        coast.Source.ShouldBe(ShootDateSource.Folder);
        coast.MomentUtc.ShouldBeNull();
        coast.TagValue.ShouldBe("2026-03-14");
        coast.FileDateUtc.ShouldBe(Utc(2026, 3, 14, 12));

        // A harbour trip: the clock was right.
        var harbour = GoProPolicy.ShootDate(Recording(Utc(2026, 3, 16, 12, 51, 44)), @"G:\GoPro\2026-03-16 Harbour\GX010163.MP4")!;
        harbour.Source.ShouldBe(ShootDateSource.Camera);
        harbour.TagValue.ShouldBe("2026-03-16 12:51:44");
        harbour.FileDateUtc.ShouldBe(Utc(2026, 3, 16, 12, 51, 44));

        // a trip: two months off — the folder's day.
        GoProPolicy.ShootDate(Recording(Utc(2025, 1, 28, 1, 3, 41)), @"G:\GoPro\2025-03-29 City break\GX010088.MP4")!.Source.ShouldBe(ShootDateSource.Folder);

        // A trip is up to 30 days long; later is the folder's day again.
        GoProPolicy.ShootDate(Recording(Utc(2026, 4, 12, 10)), @"G:\GoPro\2026-03-13 Lakes\GX010134.MP4")!.Source.ShouldBe(ShootDateSource.Camera);
        GoProPolicy.ShootDate(Recording(Utc(2026, 4, 13, 10)), @"G:\GoPro\2026-03-13 Lakes\GX010134.MP4")!.Source.ShouldBe(ShootDateSource.Folder);
    }

    [Fact]
    public void The_cameras_time_zone_decides_the_day_of_a_recording_near_midnight()
    {
        // 23:30 UTC is 00:30 the next day in Central Europe (the camera wrote +60 minutes).
        var late = Utc(2026, 3, 15, 23, 30);
        GoProPolicy.ShootDate(Recording(late, zone: 60), @"G:\GoPro\2026-03-16 Harbour\GX010163.MP4")!.Source.ShouldBe(ShootDateSource.Camera);
        GoProPolicy.ShootDate(Recording(late, zone: null), @"G:\GoPro\2026-03-16 Harbour\GX010163.MP4")!.Source.ShouldBe(ShootDateSource.Folder);
    }

    [Fact]
    public void The_gps_time_wins_when_the_receiver_had_it()
    {
        // A lakeside trip: the camera said 15 July, the satellites 14 September — the folder's date.
        var lakeside = GoProPolicy.ShootDate(Recording(Utc(2024, 7, 15, 12, 41, 25), Utc(2024, 9, 14, 13, 6, 55)), @"G:\GoPro\2024-09-14 Lakeside\GX010052.MP4")!;
        lakeside.Source.ShouldBe(ShootDateSource.Gps);
        lakeside.TagValue.ShouldBe("2024-09-14 13:06:55");

        // Without the satellites the receiver reports its own start (7 March 2021) — never a recording date.
        GoProPolicy.IsReceiverStart(Utc(2021, 3, 7, 0, 0, 3)).ShouldBeTrue();
        GoProPolicy.ShootDate(Recording(Utc(2024, 7, 15, 12, 32, 19), Utc(2021, 3, 7, 0, 0, 3)), @"G:\GoPro\2024-09-14 Lakeside\GX010047.MP4")!.Source
            .ShouldBe(ShootDateSource.Folder);

        // Without a date in the folder's name: the GPS time, then the camera's clock as it is.
        GoProPolicy.ShootDate(Recording(Utc(2025, 1, 28, 1, 3, 41), Utc(2025, 3, 29, 9, 0)), @"G:\Clips\GX010088.MP4")!.Source.ShouldBe(ShootDateSource.Gps);
        GoProPolicy.ShootDate(Recording(Utc(2025, 1, 28, 1, 3, 41)), @"G:\Clips\GX010088.MP4")!.Source.ShouldBe(ShootDateSource.Camera);
        GoProPolicy.ShootDate(Recording(null), @"G:\Clips\GX010088.MP4").ShouldBeNull();
    }

    [Fact]
    public void The_encode_carries_the_date_the_camera_and_its_settings_as_tags()
    {
        var output = GoProPolicy.Output(Recording(Utc(2026, 3, 11, 21, 8, 21)), @"G:\GoPro\2026-03-13 Lakes\GX010141.MP4");

        output.TelemetryIndex.ShouldBe(3);
        output.TimecodeIndex.ShouldBe(2);
        output.Tags.ShouldBe(
        [
            new("DATE_RECORDED", "2026-03-13"),
            new("DATE_RECORDED_FROM", "folder name (the camera clock did not match)"),
            new("CAMERA", "GoPro HERO11 Black"),
            new("CAMERA_FIRMWARE", "H22.01.02.32.00"),
            new("CAMERA_SETTINGS", "lens Linear · HyperSmooth on · Protune on (colour Natural, sharpness High, white balance Auto) · bit rate Standard"),
            new("TIMECODE", "22:07:01:17"),
        ]);

        GoProPolicy.Settings(new GoProCamera(null, null, Protune: false)).ShouldBe("Protune off");
        GoProPolicy.LensName("W").ShouldBe("Wide");
        GoProPolicy.LensName("Q").ShouldBe("Q");
    }

    [Fact]
    public void A_clip_up_to_a_minute_is_measured_whole_and_the_gopro_ranges_reach_further_than_the_films()
    {
        GoProPolicy.MeasuresWhole(TimeSpan.FromSeconds(25)).ShouldBeTrue();
        GoProPolicy.MeasuresWhole(TimeSpan.FromSeconds(60)).ShouldBeTrue();
        GoProPolicy.MeasuresWhole(TimeSpan.FromSeconds(61)).ShouldBeFalse();
        GoProPolicy.MeasuresWhole(TimeSpan.Zero).ShouldBeFalse();

        // Not longer than its samples together: a trip thorough six samples of 20 s overlapped on clips of 64 and 87 s.
        GoProPolicy.MeasuresWhole(TimeSpan.FromSeconds(87), TimeSpan.FromSeconds(120)).ShouldBeTrue();
        GoProPolicy.MeasuresWhole(TimeSpan.FromSeconds(121), TimeSpan.FromSeconds(120)).ShouldBeFalse();
        GoProPolicy.MeasuresWhole(TimeSpan.FromSeconds(87), TimeSpan.FromSeconds(40)).ShouldBeFalse();

        // The forest of a trip reached VMAF 95 only at x265 ≈ 41 and beyond AV1 58; far above the target the
        // search jumps on the curve, here to the end of the encoder's range.
        GoProPolicy.RangeFor(VideoEncoder.X265).Maximum.ShouldBe(45);
        GoProPolicy.RangeFor(VideoEncoder.SvtAv1).Maximum.ShouldBe(TranscodeSettings.MaximumAv1Quality);
        CrfSearchPolicy.Next([new CrfProbe(55, 99.8, 99.5, 2_000_000, 9)], 95, 48, null, GoProPolicy.Av1Range).ShouldBe(63);
    }

    [Fact]
    public void A_gopro_source_is_planned_with_what_its_encode_keeps_and_a_film_without()
    {
        var video = new VideoStreamInfo("hevc", "Main", 3840, 2160, 29.97, 8, null, null, null, HdrFormat.Sdr, null, null, "16:9", "progressive", null);
        var audio = new SourceTrack(1, TrackKind.Audio, "aac", "LC", 2, 189_000, null, null, true, false, null);
        var clip = new TranscodeSource(@"G:\GoPro\2026-03-14 Coast\GX010152.MP4", 190_000_000, TimeSpan.FromSeconds(34), "mov,mp4,m4a,3gp,3g2,mj2", 0, video,
            null, null, null, [audio], 0, 0, 0, null, Recording(Utc(2026, 3, 11, 21, 8, 19)));
        clip.Kind.ShouldBe(EncodeSourceKind.GoPro);

        var plan = TranscodePlanner.Plan(clip, TranscodeSettings.Default with { Encoder = VideoEncoder.SvtAv1, Quality = 48 }, new HdrCapabilities(false, false, true)).Value;
        plan.GoPro.ShouldNotBeNull();
        plan.GoPro!.Date!.TagValue.ShouldBe("2026-03-14");
        plan.Notes.ShouldContain(note => note.Contains("folder's day (2026-03-14)", StringComparison.Ordinal));
        plan.Tracks.Kept.Single().Action.ShouldBe(TrackAction.Copy);

        var film = clip with { GoPro = null };
        film.Kind.ShouldBe(EncodeSourceKind.Film);
        TranscodePlanner.Plan(film, TranscodeSettings.Default, new HdrCapabilities(false, false, true)).Value.GoPro.ShouldBeNull();
    }

    [Fact]
    public void A_trip_starts_at_the_median_of_its_answers_in_the_newest_answers_encoder()
    {
        // a trip: 59, 58, 55, 52, 59, 56, 42 (a waterfall) — the median 56, not the waterfall's 42.
        SuggestPoint[] answers = [.. new double[] { 42, 56, 59, 52, 55, 58, 59 }.Select(crf => new SuggestPoint(VideoEncoder.SvtAv1, crf))];
        GoProPolicy.TripStart(answers).ShouldBe(new SuggestPoint(VideoEncoder.SvtAv1, 56));
        GoProPolicy.TripStart([new SuggestPoint(VideoEncoder.SvtAv1, 57), new SuggestPoint(VideoEncoder.SvtAv1, 58)]).ShouldBe(new SuggestPoint(VideoEncoder.SvtAv1, 58));
        GoProPolicy.TripStart([]).ShouldBeNull();

        // An x265 answer counts at the AV1 CRF of about the same quality (x265 21 ≈ AV1 18).
        GoProPolicy.TripStart([new SuggestPoint(VideoEncoder.SvtAv1, 18), new SuggestPoint(VideoEncoder.X265, 21), new SuggestPoint(VideoEncoder.SvtAv1, 18)])
            .ShouldBe(new SuggestPoint(VideoEncoder.SvtAv1, 18));
    }

    [Fact]
    public void A_search_from_the_trips_answer_takes_a_first_step_of_two_near_the_target_and_jumps_on_the_curve_far_from_it()
    {
        // Six of nineteen clips of a trip passed at the start and fell to VMAF 73–85 five CRF higher: near the target the first step is 2.
        var range = GoProPolicy.Av1Range with { FirstStep = GoProPolicy.FirstStepFromTrip };
        CrfSearchPolicy.Next([new CrfProbe(58, 95.4, 95.4, 2_000_000, 4)], 95, 58, null, range).ShouldBe(60);
        CrfSearchPolicy.Next([new CrfProbe(59, 93.8, 93.8, 2_000_000, 4)], 95, 59, null, range).ShouldBe(57);
        CrfSearchPolicy.Next([new CrfProbe(58, 95.4, 95.4, 2_000_000, 4)], 95, 58, null, GoProPolicy.Av1Range).ShouldBe(63);

        // Further than 3 below it jumps by the typical slope of ln(100 − VMAF): 59 − (ln 10.2 − ln 5) / 0.08 = 50.1.
        CrfSearchPolicy.Next([new CrfProbe(59, 89.8, 89.8, 2_000_000, 4)], 95, 59, null, range).ShouldBe(50);

        // From the second probe on the measured curve aims, rounded past the target.
        CrfSearchPolicy.Next([new CrfProbe(59, 89.8, 89.8, 2_000_000, 4), new CrfProbe(57, 94.3, 94.3, 2_200_000, 4)], 95, 59, null, range).ShouldBe(56);
    }

    [Fact]
    public void A_night_clip_far_below_the_target_is_bracketed_in_three_probes_instead_of_running_out_after_six()
    {
        // A night street clip of a trip: 62 → 66.5, 60 → 73.5, 55 → 80.4, 50 → 84.9, 45 → 88.6, 40 → 92.3, then out of probes.
        var range = GoProPolicy.Av1Range with { FirstStep = GoProPolicy.FirstStepFromTrip };
        CrfProbe[] probes = [new(62, 66.5, 66.5, 400_000, 7)];
        CrfSearchPolicy.Next(probes, 95, 62, null, range).ShouldBe(47);

        probes = [.. probes, new(47, 87.2, 87.2, 900_000, 6)];
        CrfSearchPolicy.Next(probes, 95, 62, null, range).ShouldBe(32);

        probes = [.. probes, new(32, 95.9, 95.9, 2_500_000, 5)];
        CrfSearchPolicy.Next(probes, 95, 62, null, range).ShouldBe(35);

        // The films keep their straight line and step of 5.
        CrfSearchPolicy.Next([new CrfProbe(30, 66.5, 66.5, 400_000, 7)], 95, 30, null, CrfSearchPolicy.Av1Range).ShouldBe(25);
    }

    [Fact]
    public void A_clip_is_copied_only_when_the_size_ends_the_search_not_when_the_search_runs_out_of_probes()
    {
        // A clip of a trip: at AV1 40 VMAF 92.3 and 8 MB of 62 MB — far within the 50 MB limit, a lower CRF would still pay off.
        SizedProbe[] night = [new(new CrfProbe(45, 88.6, 88.6, 0, 6), 7_400_000), new(new CrfProbe(40, 92.3, 92.3, 0, 6), 8_000_000)];
        CrfSearchPolicy.SizeEndsSearch(night, 95, 50_000_000, GoProPolicy.Av1Range).ShouldBeFalse();

        // A waterfall clip of a trip: at AV1 42 VMAF 94.7 and 13 % smaller — one CRF lower would pass the limit.
        SizedProbe[] water = [new(new CrfProbe(44, 94.0, 94.0, 0, 6), 280_000_000), new(new CrfProbe(42, 94.7, 94.7, 0, 6), 311_000_000)];
        CrfSearchPolicy.SizeEndsSearch(water, 95, 316_000_000, GoProPolicy.Av1Range).ShouldBeTrue();

        // A CRF that reached the target within the limit, or no limit at all, never ends it by size.
        CrfSearchPolicy.SizeEndsSearch([.. water, new(new CrfProbe(41, 95.1, 95.1, 0, 6), 315_000_000)], 95, 316_000_000, GoProPolicy.Av1Range).ShouldBeFalse();
        CrfSearchPolicy.SizeEndsSearch(water, 95, 0, GoProPolicy.Av1Range).ShouldBeFalse();
    }

    [Fact]
    public void A_clip_that_does_not_pay_off_has_its_video_copied_unchanged()
    {
        var video = new VideoStreamInfo("hevc", "Main", 3840, 2160, 29.97, 8, "yuvj420p", null, null, HdrFormat.Sdr, null, null, "16:9", "progressive", null);
        var clip = new TranscodeSource(@"G:\GoPro\2026-03-13 Lakes\GX010139.MP4", 358_257_873, TimeSpan.FromSeconds(63), "mov,mp4,m4a,3gp,3g2,mj2", 0, video,
            null, null, null, [new SourceTrack(1, TrackKind.Audio, "aac", "LC", 2, 189_000, null, null, true, false, null)], 0, 0, 0, null, Recording(Utc(2026, 3, 13, 9)));
        var copy = TranscodeSettings.Default with { Encoder = VideoEncoder.SvtAv1, Quality = 42, CopyVideo = true, RateControl = RateControlMode.TargetSize, TargetSizeBytes = 1 };
        var capabilities = new HdrCapabilities(false, false, true);

        var plan = TranscodePlanner.Plan(clip, copy, capabilities).Value;
        (plan.IsTwoPass, plan.VideoKbps).ShouldBe((false, null));
        PartPolicy.OnePieceReason(plan).ShouldBe("the video is copied unchanged");
        var estimate = EstimatePolicy.Estimate(plan, 2);
        estimate.ExpectedBytes.ShouldBe(clip.SizeBytes);
        estimate.ExpectedTime.ShouldBeLessThan(TimeSpan.FromSeconds(10));

        // A film is remuxed on the Health page.
        TranscodePlanner.Plan(clip with { GoPro = null }, copy, capabilities).Error!.Code.ShouldBe("Transcode.CopyOnlyGoPro");

        // The suggestion to copy is what Accept all takes; accepting it copies, another measured point re-encodes.
        var measured = TranscodeSettings.Default with { Encoder = VideoEncoder.SvtAv1, Quality = 48 };
        var suggestion = SuggestionPolicyTests.Suggestion(measured, expectedBytes: 312_702_144, sourceBytes: 358_257_873) with { ReachedTarget = false, SizeLimitBytes = 286_606_298 };
        (suggestion.IsRecommended, suggestion.CanAccept).ShouldBe((false, false));
        suggestion = suggestion with { CopyVideo = true };
        (suggestion.IsRecommended, suggestion.CanAccept).ShouldBe((true, true));
        SuggestionPolicy.Status(measured, suggestion).ShouldBe(SuggestionStatus.Open);
        var applied = SuggestionPolicy.Apply(measured, suggestion);
        applied.CopyVideo.ShouldBeTrue();
        SuggestionPolicy.Status(applied, suggestion).ShouldBe(SuggestionStatus.Accepted);
        SuggestionPolicy.Apply(measured, suggestion, suggestion.Results[0]).CopyVideo.ShouldBeFalse();

        // A copied video is named like the source (as a remux); re-encoded, the suffix comes back; a name of a real own stays.
        OutputNamingPolicy.ForSettings(@"G:\Encodes\Lake trip\GX010139 [AV1].mkv", measured, applied).ShouldBe(@"G:\Encodes\Lake trip\GX010139.mkv");
        OutputNamingPolicy.ForSettings(@"G:\Encodes\Lake trip\GX010139.mkv", applied, measured).ShouldBe(@"G:\Encodes\Lake trip\GX010139 [AV1].mkv");
        OutputNamingPolicy.ForSettings(@"G:\Encodes\Lake trip\Waterfall.mkv", measured, measured with { Encoder = VideoEncoder.X265 }).ShouldBe(@"G:\Encodes\Lake trip\Waterfall.mkv");
    }

    [Fact]
    public void A_queue_entry_knows_whether_it_is_a_gopro_clip()
    {
        var now = Utc(2026, 10, 28, 12);
        TranscodeEntry.Queue(null, "Film", @"F:\Film.mkv", 1, now, "1080p", TranscodeSettings.Default, @"G:\Encodes\Film [x265].mkv", [], 1, now).Value.Kind
            .ShouldBe(EncodeSourceKind.Film);
        TranscodeEntry.Queue(null, "2026-03-14 Coast · GX010152", @"G:\GoPro\2026-03-14 Coast\GX010152.MP4", 1, now, "GoPro", TranscodeSettings.Default,
            @"G:\Encodes\2026-03-14 Coast\GX010152 [AV1].mkv", [], 1, now, EncodeSourceKind.GoPro).Value.Kind.ShouldBe(EncodeSourceKind.GoPro);
    }
}
