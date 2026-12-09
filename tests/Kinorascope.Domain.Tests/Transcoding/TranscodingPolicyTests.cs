using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Common;
using Kinorascope.Domain.Transcoding;
using Shouldly;
using Xunit;

namespace Kinorascope.Domain.Tests.Transcoding;

/// <summary>Re-encoding rules.</summary>
public sealed class TranscodingPolicyTests
{
    private static readonly DateTime Now = new(2026, 10, 17, 12, 0, 0, DateTimeKind.Utc);

    private static VideoStreamInfo Video(int width = 1920, int height = 1080, HdrFormat hdr = HdrFormat.Sdr, int? dvProfile = null, int? dvCompatibility = null, string codec = "h264") =>
        new(codec, null, width, height, 23.976, hdr == HdrFormat.Sdr ? 8 : 10, null, null, null, hdr, dvProfile, dvCompatibility, "16:9", "progressive", null);

    private static SourceTrack Audio(int index, string codec, int channels, long? bitrate, string? language, string? profile = null, string? title = null, bool isDefault = false) =>
        new(index, TrackKind.Audio, codec, profile, channels, bitrate, language, title, isDefault, false, null);

    private static SourceTrack Subtitle(int index, string? language, string codec = "subrip") =>
        new(index, TrackKind.Subtitle, codec, null, 0, null, language, null, false, false, null);

    private static TranscodeSource Source(params SourceTrack[] tracks) =>
        new(@"D:\Movies HD\Redline Hollow (2023)\Redline Hollow (2023).mkv", 6_000_000_000, TimeSpan.FromHours(2), "matroska,webm", 0, Video(), null, null, null, tracks, 0, 0, 12);

    [Theory]
    [InlineData(TranscodeGoal.BestQuality, ResolutionClass.Fhd1080, 20)]
    [InlineData(TranscodeGoal.Balanced, ResolutionClass.Fhd1080, 21)]
    [InlineData(TranscodeGoal.Smaller, ResolutionClass.Fhd1080, 23)]
    [InlineData(TranscodeGoal.Balanced, ResolutionClass.Uhd2160, 23)]
    [InlineData(TranscodeGoal.BestQuality, ResolutionClass.Uhd2160, 22)]
    [InlineData(TranscodeGoal.Balanced, ResolutionClass.Hd720, 20)]
    public void The_goals_map_onto_the_researched_crf_steps(TranscodeGoal goal, ResolutionClass resolution, double expected) =>
        QualityPolicy.CrfFor(goal, resolution).ShouldBe(expected);

    [Fact]
    public void The_slowest_preset_that_fits_twice_the_film_length_is_chosen()
    {
        // Measured: clean 1080p at slow 21 fps, heavy grain 10.8 fps, 2160p at slow ≈ 4.5 fps; a 23.976 fps film needs ≥ 12 fps.
        SpeedPolicy.ChooseForBudget(21.2, 23.976, 2).ShouldBe(X265Preset.Slow);
        SpeedPolicy.ChooseForBudget(10.8, 23.976, 2).ShouldBe(X265Preset.Medium);
        SpeedPolicy.ChooseForBudget(50, 23.976, 2).ShouldBe(X265Preset.Slower);
        SpeedPolicy.ChooseForBudget(2, 23.976, 2).ShouldBe(X265Preset.Fast);
        SpeedPolicy.ChooseForBudget(21.2, 23.976, 6).ShouldBe(X265Preset.Slower);
    }

    [Fact]
    public void The_time_estimate_scales_with_the_frames_and_the_passes()
    {
        SpeedPolicy.EstimateTime(TimeSpan.FromHours(1), 24, 12).ShouldBe(TimeSpan.FromHours(2));
        SpeedPolicy.EstimateTime(TimeSpan.FromHours(1), 24, 24, passes: 2).TotalHours.ShouldBe(1.4, 0.001);
        SpeedPolicy.EstimateFps(21, X265Preset.Slow, X265Preset.Medium).ShouldBe(57.75, 0.01);
    }

    [Fact]
    public void A_target_size_subtracts_every_other_stream_and_refuses_impossible_targets()
    {
        // 2 h, 2.25 GB target, AC-3 640k (576 MB) → about 1.86 Mbit/s of video.
        var audio = TargetSizePolicy.BytesFor(640, TimeSpan.FromHours(2));
        var kbps = TargetSizePolicy.VideoKbps(2_250_000_000, TimeSpan.FromHours(2), audio, ResolutionClass.Fhd1080);
        kbps.IsSuccess.ShouldBeTrue();
        kbps.Value.ShouldBeInRange(1830, 1850);

        // A lossless track alone (≈ 3 GB) makes a 2.5 GB target impossible.
        var tooSmall = TargetSizePolicy.VideoKbps(2_500_000_000, TimeSpan.FromHours(2), 3_000_000_000, ResolutionClass.Fhd1080);
        tooSmall.IsFailure.ShouldBeTrue();
        tooSmall.Error!.Code.ShouldBe("Transcode.TargetTooSmall");
    }

    [Fact]
    public void Lossy_audio_within_the_limit_is_copied_and_dts_or_lossless_is_converted_to_ac3()
    {
        var source = Source(
            Audio(1, "dts", 6, 1_509_000, "eng", "DTS", isDefault: true),
            Audio(2, "truehd", 8, null, "eng", "TrueHD + Atmos", "TrueHD Atmos 7.1"),
            Audio(3, "ac3", 2, 192_000, "srp"),
            Audio(4, "eac3", 6, 768_000, "eng"),
            Audio(5, "flac", 2, null, "eng", title: "Commentary"));

        var plan = TrackPlanPolicy.Plan(source, TranscodeSettings.Default);

        plan.Tracks.Select(p => p.Action).ShouldBe([TrackAction.Convert, TrackAction.Convert, TrackAction.Copy, TrackAction.Convert, TrackAction.Convert]);
        plan.Tracks[0].Codec.ShouldBe(AudioCodec.Ac3);
        plan.Tracks[0].Kbps.ShouldBe(640);
        plan.Tracks[1].Channels.ShouldBe(6);
        plan.Tracks[1].Title.ShouldBe("AC-3 5.1");
        plan.Tracks[4].Kbps.ShouldBe(224);
        plan.Tracks[4].Title.ShouldBeNull();
        plan.Warnings.ShouldHaveSingleItem().ShouldContain("Atmos");
    }

    [Fact]
    public void Keep_all_copies_every_audio_track()
    {
        var plan = TrackPlanPolicy.Plan(Source(Audio(1, "truehd", 8, null, "eng")), TranscodeSettings.Default with { Audio = AudioHandling.KeepAll });
        plan.Tracks.ShouldHaveSingleItem().Action.ShouldBe(TrackAction.Copy);
    }

    [Fact]
    public void Nothing_is_dropped_by_default_and_unticked_languages_are_left_out()
    {
        var source = Source(Audio(1, "ac3", 6, 640_000, "eng"), Audio(2, "ac3", 2, 192_000, "rus"), Subtitle(3, "srp"), Subtitle(4, "ru"), Subtitle(5, null));

        TrackPlanPolicy.Plan(source, TranscodeSettings.Default).Tracks.ShouldAllBe(p => p.Action != TrackAction.Drop);

        var settings = TranscodeSettings.Default with { ExcludedAudioLanguages = ["rus"], ExcludedSubtitleLanguages = ["rus", "und"] };
        var plan = TrackPlanPolicy.Plan(source, settings);
        plan.Kept.Select(p => p.Track.Index).ShouldBe([1, 3]);
        TrackPlanPolicy.Languages(source, TrackKind.Subtitle).ShouldBe(["srp", "rus", "und"]);
    }

    [Fact]
    public void At_least_one_audio_track_stays_when_every_language_is_unticked()
    {
        var source = Source(Audio(1, "ac3", 6, 640_000, "eng"), Audio(2, "dts", 6, 1_509_000, "ger", isDefault: true));
        var plan = TrackPlanPolicy.Plan(source, TranscodeSettings.Default with { ExcludedAudioLanguages = ["eng", "ger"] });

        plan.Kept.ShouldHaveSingleItem().Track.Index.ShouldBe(2);
        plan.Kept.Single().Action.ShouldBe(TrackAction.Convert);
        plan.Warnings.ShouldHaveSingleItem().ShouldContain("kept");
        plan.KeptOneAudio.ShouldBeTrue("the editor says why the unticked track stays");
        TrackPlanPolicy.Plan(source, TranscodeSettings.Default with { ExcludedAudioLanguages = ["eng"] }).KeptOneAudio.ShouldBeFalse();
    }

    [Fact]
    public void The_users_track_choice_wins_over_the_language_ticks_and_the_automatic_rule()
    {
        var source = Source(Audio(1, "dts", 6, 1_509_000, "eng"), Audio(2, "ac3", 2, 192_000, "rus"));
        var settings = TranscodeSettings.Default with
        {
            ExcludedAudioLanguages = ["rus"],
            TrackChoices = [new TrackChoice(1, TrackAction.Copy), new TrackChoice(2, TrackAction.Copy)],
        };

        TrackPlanPolicy.Plan(source, settings).Tracks.Select(p => p.Action).ShouldBe([TrackAction.Copy, TrackAction.Copy]);
    }

    [Theory]
    [InlineData("en", "eng")]
    [InlineData("eng", "eng")]
    [InlineData("sr-Latn", "srp")]
    [InlineData("scc", "srp")]
    [InlineData("hr", "hrv")]
    [InlineData("", "und")]
    [InlineData(null, "und")]
    [InlineData("deu", "ger")]
    public void Language_tags_are_normalised(string? tag, string expected) => LanguageCodes.Normalize(tag).ShouldBe(expected);

    [Fact]
    public void Unchanged_language_ticks_give_the_stored_exclusions_back_unchanged()
    {
        // A film with many languages: the stored list must survive reopening the editor and a save of something else.
        string[] stored = ["ara", "cze", "ger", "ita", "tha"];
        (string, bool)[] ticks = [("eng", false), ("ara", true), ("cze", true), ("ger", true), ("ita", true), ("tha", true)];

        LanguageCodes.Excluded(stored, ticks).ShouldBe(stored);
    }

    [Fact]
    public void Language_ticks_change_the_stored_exclusions_in_place_and_keep_languages_the_film_has_not()
    {
        // "deu" is stored in another spelling of the film's "ger"; "rus" is a language this film has no track of.
        string[] stored = ["deu", "rus", "ita"];
        (string, bool)[] ticks = [("eng", false), ("ger", true), ("ita", false), ("fre", true)];

        LanguageCodes.Excluded(stored, ticks).ShouldBe(["deu", "rus", "fre"]);
        LanguageCodes.Names(stored, "ger").ShouldBeTrue();
        LanguageCodes.Names(stored, "fre").ShouldBeFalse();
    }

    [Fact]
    public void Hdr10_is_kept_and_dolby_vision_profile_8_is_kept_or_falls_back_by_choice()
    {
        var all = new HdrCapabilities(true, true, true);
        HdrPolicy.Plan(Video(hdr: HdrFormat.Hdr10), DynamicHdrHandling.Keep, all).Mode.ShouldBe(HdrMode.Hdr10);

        var dv = Video(3840, 2160, HdrFormat.DolbyVision, 8, 1);
        var keep = HdrPolicy.Plan(dv, DynamicHdrHandling.Keep, new HdrCapabilities(false, false, false));
        keep.Mode.ShouldBe(HdrMode.KeepDolbyVision);
        keep.WritesDolbyVision.ShouldBeTrue();
        keep.BaseFormat.ShouldBe(HdrFormat.Hdr10);

        var fallBack = HdrPolicy.Plan(dv, DynamicHdrHandling.FallBackToHdr10, all);
        fallBack.Mode.ShouldBe(HdrMode.FallBack);
        fallBack.IsHdr.ShouldBeTrue();
    }

    [Fact]
    public void Dolby_vision_profile_7_needs_dovi_tool_and_profile_5_is_refused()
    {
        var p7 = Video(3840, 2160, HdrFormat.DolbyVision, 7, 6);
        HdrPolicy.Plan(p7, DynamicHdrHandling.Keep, new HdrCapabilities(true, false, false)).Mode.ShouldBe(HdrMode.ConvertDolbyVisionProfile7);
        var missing = HdrPolicy.Plan(p7, DynamicHdrHandling.Keep, new HdrCapabilities(false, false, false));
        missing.Mode.ShouldBe(HdrMode.FallBack);
        missing.MissingTool.ShouldBe("dovi_tool");

        HdrPolicy.Plan(Video(3840, 2160, HdrFormat.DolbyVision, 5, 0), DynamicHdrHandling.FallBackToHdr10, new HdrCapabilities(true, true, true))
            .Mode.ShouldBe(HdrMode.Refused);
    }

    [Fact]
    public void Hdr10_plus_is_kept_only_with_hdr10plus_tool_and_an_hdr10_plus_x265()
    {
        var video = Video(3840, 1600, HdrFormat.Hdr10Plus);
        HdrPolicy.Plan(video, DynamicHdrHandling.Keep, new HdrCapabilities(false, true, true)).Mode.ShouldBe(HdrMode.KeepHdr10Plus);
        var missing = HdrPolicy.Plan(video, DynamicHdrHandling.Keep, new HdrCapabilities(false, false, true));
        missing.Mode.ShouldBe(HdrMode.FallBack);
        missing.MissingTool.ShouldBe("hdr10plus_tool");
        HdrPolicy.Plan(video, DynamicHdrHandling.Keep, new HdrCapabilities(false, true, false)).Mode.ShouldBe(HdrMode.FallBack);
    }

    [Fact]
    public void The_output_keeps_the_source_name_with_a_suffix_in_a_folder_named_like_the_source_folder()
    {
        var source = @"D:\Movies HD\Heroverse\Skyward Covenant (2012)\Skyward Covenant (2012).mkv";

        OutputNamingPolicy.OutputPath(@"I:\Encodes", source, OutputFolderLayout.SourceFolderName, " [x265]", @"Heroverse\Skyward Covenant (2012)")
            .Value.ShouldBe(@"I:\Encodes\Heroverse\Skyward Covenant (2012)\Skyward Covenant (2012) [x265].mkv");
        OutputNamingPolicy.OutputPath(@"I:\Encodes", source, OutputFolderLayout.SourceFolderName, " [x265]")
            .Value.ShouldBe(@"I:\Encodes\Skyward Covenant (2012)\Skyward Covenant (2012) [x265].mkv");
        OutputNamingPolicy.OutputPath(@"I:\Encodes", @"D:\Downloads\film.mp4", OutputFolderLayout.Flat, " [x265]")
            .Value.ShouldBe(@"I:\Encodes\film [x265].mkv");
        OutputNamingPolicy.PartialPath(@"I:\Encodes\A\A [x265].mkv").ShouldBe(@"I:\Encodes\A\A [x265].partial.mkv");
        OutputNamingPolicy.IsPartial(@"I:\Encodes\A\A [x265].partial.mkv").ShouldBeTrue();
        OutputNamingPolicy.IsPartial(@"I:\Encodes\A\A [x265].mkv").ShouldBeFalse();
    }

    [Fact]
    public void An_output_that_would_overwrite_the_source_or_leave_the_encode_folder_is_refused()
    {
        OutputNamingPolicy.OutputPath(@"D:\Movies HD", @"D:\Movies HD\A.mkv", OutputFolderLayout.Flat, string.Empty)
            .Error!.Code.ShouldBe("Transcode.OutputIsSource");
        OutputNamingPolicy.OutputPath(@"I:\Encodes", @"D:\Movies HD\A\A.mkv", OutputFolderLayout.SourceFolderName, " [x265]", @"..\..\Windows")
            .Error!.Code.ShouldBe("Transcode.InvalidFolder");
        OutputNamingPolicy.OutputPath("Encodes", @"F:\A\A.mkv", OutputFolderLayout.Flat, " [x265]").Error!.Code.ShouldBe("Transcode.NoEncodeFolder");
        OutputNamingPolicy.OutputPath(@"I:\Encodes", @"F:\A\A.mkv", OutputFolderLayout.Flat, " [x265]?").Error!.Code.ShouldBe("Transcode.InvalidSuffix");
    }

    [Fact]
    public void Candidates_are_older_codec_hd_films_and_hevc_or_sd_files_are_hidden_with_a_warning()
    {
        var h264 = new TechnicalProfile("matroska,webm", TimeSpan.FromHours(2), 6_600_000, Video(), [new AudioStreamInfo("dts", 6, "eng")], 2);
        var candidate = CandidatePolicy.Evaluate(h264, 6_000_000_000);
        candidate.Kind.ShouldBe(CandidateKind.Candidate);
        candidate.ExpectedSavingBytes.ShouldBeGreaterThan(2_500_000_000);
        candidate.Warning.ShouldBeNull();

        var hevc = h264 with { Video = Video(codec: "hevc") };
        CandidatePolicy.Evaluate(hevc, 3_000_000_000).Kind.ShouldBe(CandidateKind.AlreadyEfficient);

        var sd = h264 with { Video = Video(720, 304, codec: "mpeg4") };
        CandidatePolicy.Evaluate(sd, 700_000_000).Kind.ShouldBe(CandidateKind.StandardDefinition);
    }

    [Fact]
    public void A_video_bitrate_larger_than_the_file_is_not_believed_and_the_saving_shows_as_a_share_of_the_file()
    {
        // 1.5 GB for 100 minutes is 2.0 Mbit/s for the whole file, while its video stream says 6.5 Mbit/s (a tag of an earlier file).
        var length = TimeSpan.FromMinutes(100);
        var size = 1_507_202_684L;
        var stale = new TechnicalProfile("matroska,webm", length, 2_011_470, Video() with { Bitrate = 6_571_408 }, [new AudioStreamInfo("ac3", 6, "eng")], 2);
        var unknown = stale with { Video = Video() };

        var estimate = CandidatePolicy.Evaluate(stale, size);
        estimate.ExpectedSavingBytes.ShouldBeGreaterThan(0, "the video was believed to be larger than the file and the saving was 0");
        estimate.ShouldBe(CandidatePolicy.Evaluate(unknown, size), "a bitrate the file cannot hold counts like none");
        estimate.SavingPercent(size).ShouldBe(100.0 * estimate.ExpectedSavingBytes / size, 1e-9);
        estimate.SavingPercent(0).ShouldBe(0);

        var believable = stale with { Video = Video() with { Bitrate = 1_200_000 } };
        CandidatePolicy.Evaluate(believable, size).ExpectedSavingBytes.ShouldBeGreaterThan(estimate.ExpectedSavingBytes,
            "a video bitrate the file can hold is still used");
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("psy-rdoq=2:no-sao:deblock=-2,-2", true)]
    [InlineData("master-display=G(13250,34500)B(7500,3000)R(34000,16000)WP(15635,16450)L(10000000,50)", true)]
    [InlineData("stats=I:\\x.log", false)]
    [InlineData("csv=out.csv", false)]
    [InlineData("dhdr10-info=a.json", false)]
    [InlineData("psy-rd=1\"", false)]
    [InlineData("aq-mode=3::sao", false)]
    [InlineData("no-pass", false)]
    public void Extra_x265_parameters_that_touch_files_or_are_managed_by_the_app_are_refused(string? parameters, bool valid) =>
        X265ParamsPolicy.Validate(parameters).IsSuccess.ShouldBe(valid);

    [Fact]
    public void Extra_parameters_override_the_recommended_ones()
    {
        var merged = X265ParamsPolicy.Merge(QualityPolicy.RecommendedParams(false), X265ParamsPolicy.Parse("aq-mode=2:no-strong-intra-smoothing:psy-rdoq=2"));
        merged.ShouldBe("aq-mode=2:no-strong-intra-smoothing:deblock=-1,-1:psy-rdoq=2");
    }

    [Fact]
    public void Settings_are_validated()
    {
        TranscodeSettings.Default.Validate().IsSuccess.ShouldBeTrue();
        (TranscodeSettings.Default with { Quality = 60 }).Validate().Error!.Code.ShouldBe("Transcode.InvalidQuality");
        (TranscodeSettings.Default with { RateControl = RateControlMode.TargetSize }).Validate().Error!.Code.ShouldBe("Transcode.MissingTargetSize");
        (TranscodeSettings.Default with { RateControl = RateControlMode.CappedCrf }).Validate().Error!.Code.ShouldBe("Transcode.MissingVbv");
        (TranscodeSettings.Default with { Encoder = VideoEncoder.QuickSync, RateControl = RateControlMode.TargetSize, TargetSizeBytes = 1 })
            .Validate().Error!.Code.ShouldBe("Transcode.UnsupportedRateControl");
        (TranscodeSettings.Default with { Tune = "film" }).Validate().Error!.Code.ShouldBe("Transcode.InvalidTune");
    }

    [Fact]
    public void The_estimate_uses_the_measured_speeds_until_a_test_segment_measured_this_film()
    {
        // 2 h 1080p H.264 source, 5.6 GB of video + DTS 1509k (converted to AC-3 640k).
        var source = Source(Audio(1, "dts", 6, 1_509_000, "eng", "DTS")) with { VideoBytes = 5_600_000_000 };
        var plan = TranscodePlanner.Plan(source, TranscodeSettings.Default, new HdrCapabilities(false, false, false)).Value;

        var rough = EstimatePolicy.Estimate(plan, 2);
        rough.IsMeasured.ShouldBeFalse();
        rough.SuggestedPreset.ShouldBe(X265Preset.Slow);
        rough.ExpectedFps.ShouldBe(16, 0.01);
        rough.ExpectedTime.TotalHours.ShouldBe(3.0, 0.01);
        rough.FitsBudget.ShouldBeTrue("3 h for a 2 h film is within 2 × the film length");
        EstimatePolicy.Estimate(plan, 1.2).FitsBudget.ShouldBeFalse();
        rough.ExpectedBytes.ShouldBeInRange(2_400_000_000, 5_000_000_000);

        var measured = EstimatePolicy.Estimate(plan, 2, new SegmentMeasurement(21.2, 275_000, X265Preset.Slow));
        measured.IsMeasured.ShouldBeTrue();
        measured.ExpectedTime.TotalHours.ShouldBe(2 * 23.976 / 21.2, 0.01);
        measured.FitsBudget.ShouldBeTrue();
        measured.ExpectedBytes.ShouldBe((long)(275_000 * 7200) + plan.OtherStreamsBytes);

        var target = EstimatePolicy.Estimate(TranscodePlanner.Plan(source, TranscodeSettings.Default with { RateControl = RateControlMode.TargetSize, TargetSizeBytes = 2_300_000_000 },
            new HdrCapabilities(false, false, false)).Value, 2);
        target.ExpectedBytes.ShouldBe(2_300_000_000);
        target.ExpectedTime.TotalHours.ShouldBe(3.0 * 1.4, 0.01);
    }

    [Fact]
    public void A_queue_entry_runs_through_its_lifecycle_and_keeps_its_result()
    {
        var entry = TranscodeEntry.Queue(MediaItemId.New(), "Redline Hollow (2023)", @"D:\Movies HD\Redline Hollow (2023)\Redline Hollow (2023).mkv", 6_000_000_000, Now,
            "1080p H.264 · DTS 5.1", TranscodeSettings.Default, @"I:\Encodes\Redline Hollow (2023)\Redline Hollow (2023) [x265].mkv", ["note"], 1, Now).Value;
        entry.State.ShouldBe(TranscodeState.Queued);
        entry.ChangeSettings(TranscodeSettings.Default with { Quality = 20 }, entry.OutputPath, [], Now).IsSuccess.ShouldBeTrue();

        entry.Start(@"F:\KinorascopeData\logs\encode.log", Now);
        entry.ChangeSettings(TranscodeSettings.Default, entry.OutputPath, [], Now).IsFailure.ShouldBeTrue();
        entry.Pause(Now);
        entry.Resume(Now);
        entry.Complete(new TranscodeResult(2_200_000_000, TimeSpan.FromHours(1.8), 18.5, 95.4, 93.1, HdrMode.Sdr, X265Preset.Slow, "ffmpeg …", ["ok"], []), Now);

        entry.State.ShouldBe(TranscodeState.Completed);
        entry.IsFinished.ShouldBeTrue();
        entry.Attempts.ShouldBe(1);
        Should.Throw<DomainException>(() => entry.Start("x", Now));
    }

    [Fact]
    public void Warnings_after_the_verification_keep_the_output_but_mark_the_entry()
    {
        var entry = TranscodeEntry.Queue(null, string.Empty, @"D:\x.mkv", 1, Now, string.Empty, TranscodeSettings.Default, @"I:\Encodes\x [x265].mkv", [], 1, Now).Value;
        entry.Title.ShouldBe("x.mkv");
        entry.Start("log", Now);
        entry.Complete(new TranscodeResult(1, TimeSpan.FromMinutes(1), 10, null, null, HdrMode.Sdr, X265Preset.Slow, "ffmpeg", [], ["duration differs"]), Now);
        entry.State.ShouldBe(TranscodeState.CompletedWithWarnings);
    }

    [Fact]
    public void A_failed_or_interrupted_entry_can_be_queued_again_and_invalid_settings_are_refused()
    {
        var entry = TranscodeEntry.Queue(null, "x", @"D:\x.mkv", 1, Now, string.Empty, TranscodeSettings.Default, @"I:\Encodes\x.mkv", [], 1, Now).Value;
        entry.Start("log", Now);
        entry.Fail("ffmpeg exited with 1", Now);
        entry.Requeue(5, Now);
        entry.State.ShouldBe(TranscodeState.Queued);
        entry.Position.ShouldBe(5);

        TranscodeEntry.Queue(null, "x", @"D:\x.mkv", 1, Now, string.Empty, TranscodeSettings.Default with { Quality = -1 }, @"I:\Encodes\x.mkv", [], 1, Now)
            .IsFailure.ShouldBeTrue();
    }

    [Fact]
    public void Frame_times_less_than_half_a_frame_off_keep_every_frame_in_its_place()
    {
        // The concert film (2026-11-24): the source 8 ms off the 24 fps grid from frame 72, the encode on the grid — every frame once,
        // nearer its own time than its neighbour's: the parts stay. A frame a whole frame late, twice or missing does not.
        var source = Enumerable.Range(0, 200).Select(n => Math.Round((n / 24.0) + (n >= 72 ? 0.008 : 0), 3)).ToList();
        var grid = Enumerable.Range(0, 200).Select(n => Math.Round(n / 24.0, 3)).ToList();
        var frame = 1 / 24.0;

        var rounded = EncodeStagePolicy.CompareTimeline(source, grid);
        rounded.Passed.ShouldBeFalse();
        rounded.KeepsEveryFrameInItsPlace(frame).ShouldBeTrue();
        rounded.KeepsEveryFrameInItsPlace(0).ShouldBeFalse("without the frame rate nothing is assumed");

        var late = source.Select((time, n) => n >= 150 ? time + frame : time).ToList();
        EncodeStagePolicy.CompareTimeline(source, late).KeepsEveryFrameInItsPlace(frame).ShouldBeFalse();
        var twice = source.Select((time, n) => n == 100 ? source[99] : time).ToList();
        EncodeStagePolicy.CompareTimeline(source, twice).KeepsEveryFrameInItsPlace(frame).ShouldBeFalse();
        EncodeStagePolicy.CompareTimeline(source, source.Take(199).ToList()).KeepsEveryFrameInItsPlace(frame).ShouldBeFalse();
        EncodeStagePolicy.CompareTimeline(source, source).KeepsEveryFrameInItsPlace(frame).ShouldBeTrue();
    }

    private static SourceTrack Pgs(int index, string language, bool isDefault = false, bool isForced = false) =>
        new(index, TrackKind.Subtitle, "hdmv_pgs_subtitle", null, 0, null, language, null, isDefault, isForced, null);

    private static int[] Marked(TrackPlanResult plan, TrackKind kind) =>
        [.. plan.Tracks.Where(p => p.Track.Kind == kind && p.IsDefault).Select(p => p.Track.Index)];

    [Fact]
    public void A_source_that_marks_every_track_default_gets_one_default_track_per_kind()
    {
        // A concert film (2026-11-23): all three audio and all four subtitle tracks marked default; TrueHD and English kept.
        var source = Source(
            Audio(1, "pcm_s24le", 2, null, "eng", isDefault: true), Audio(2, "truehd", 8, null, "eng", isDefault: true), Audio(3, "ac3", 6, 640_000, "eng", isDefault: true),
            Pgs(4, "eng", true), Pgs(5, "ger", true), Pgs(6, "spa", true), Pgs(7, "fre", true));
        var kept = TranscodeSettings.Default with
        {
            TrackChoices = [new(1, TrackAction.Drop), new(3, TrackAction.Drop), new(5, TrackAction.Drop), new(6, TrackAction.Drop), new(7, TrackAction.Drop)],
        };

        var plan = TrackPlanPolicy.Plan(source, kept);
        Marked(plan, TrackKind.Audio).ShouldBe([2]);
        Marked(plan, TrackKind.Subtitle).ShouldBe([4], "as the file marks it");

        // Subtitles off: by the rule, by the film's own choice — the film's choice wins over a language rule.
        Marked(TrackPlanPolicy.Plan(source, kept with { NoDefaultSubtitle = true }), TrackKind.Subtitle).ShouldBeEmpty();
        Marked(TrackPlanPolicy.Plan(source, kept with { DefaultSubtitleTrack = TranscodeSettings.NoTrack, DefaultSubtitleLanguages = ["eng"] }), TrackKind.Subtitle).ShouldBeEmpty();
        Marked(TrackPlanPolicy.Plan(source, kept with { DefaultSubtitleTrack = 4, NoDefaultSubtitle = true }), TrackKind.Subtitle).ShouldBe([4]);

        // Everything kept: still one per kind, the first the file marks.
        var all = TrackPlanPolicy.Plan(source, TranscodeSettings.Default);
        Marked(all, TrackKind.Audio).ShouldBe([1]);
        Marked(all, TrackKind.Subtitle).ShouldBe([4]);
    }

    [Fact]
    public void A_dropped_default_track_passes_the_default_on_to_the_first_kept_audio_track_and_to_no_subtitle()
    {
        var source = Source(Audio(1, "ac3", 6, 640_000, "eng", isDefault: true), Audio(2, "ac3", 6, 448_000, "ger"), Pgs(3, "eng", true), Pgs(4, "ger"));
        var plan = TrackPlanPolicy.Plan(source, TranscodeSettings.Default with { TrackChoices = [new(1, TrackAction.Drop), new(3, TrackAction.Drop)] });

        Marked(plan, TrackKind.Audio).ShouldBe([2], "a player always starts with a sound track");
        Marked(plan, TrackKind.Subtitle).ShouldBeEmpty("no kept subtitle is marked in the file");
        plan.Tracks.Where(p => p.Action == TrackAction.Drop).ShouldAllBe(p => !p.IsDefault);
    }

    [Fact]
    public void The_film_choice_wins_then_the_first_preferred_language_with_a_kept_track_then_the_file()
    {
        var source = Source(Audio(1, "ac3", 6, 640_000, "eng", isDefault: true), Audio(2, "ac3", 2, 192_000, "srp"), Audio(3, "ac3", 2, 192_000, "hrv"),
            Pgs(4, "eng", isForced: true), Pgs(5, "eng"), Pgs(6, "srp"));
        var rule = TranscodeSettings.Default with { DefaultAudioLanguages = ["bos", "hrv", "srp"], DefaultSubtitleLanguages = ["eng"] };

        var plan = TrackPlanPolicy.Plan(source, rule);
        Marked(plan, TrackKind.Audio).ShouldBe([3], "Bosnian has no track, Croatian comes before Serbian");
        Marked(plan, TrackKind.Subtitle).ShouldBe([5], "the full English track, not the forced one");

        Marked(TrackPlanPolicy.Plan(source, rule with { DefaultAudioTrack = 2 }), TrackKind.Audio).ShouldBe([2]);

        // A chosen track that is left out does not count — the rule decides until it is ticked again; Automatic shows the rule's track.
        var dropped = rule with { DefaultAudioTrack = 2, TrackChoices = [new(2, TrackAction.Drop)] };
        Marked(TrackPlanPolicy.Plan(source, dropped), TrackKind.Audio).ShouldBe([3]);
        TrackPlanPolicy.DefaultTrack(TrackPlanPolicy.Plan(source, rule with { DefaultAudioTrack = 2 }).Tracks, TrackKind.Audio, rule with { DefaultAudioTrack = 2 }, ignoreChoice: true)
            .ShouldBe(3);

        // No language of the rule kept: the file's own mark.
        Marked(TrackPlanPolicy.Plan(source, TranscodeSettings.Default with { DefaultAudioLanguages = ["jpn"] }), TrackKind.Audio).ShouldBe([1]);
    }

    [Fact]
    public void Settings_with_another_default_track_or_another_order_of_default_languages_are_not_the_same()
    {
        var stored = TranscodeSettings.Default with { DefaultAudioLanguages = ["srp", "eng"], DefaultSubtitleLanguages = ["srp"] };

        (stored with { DefaultAudioLanguages = ["sr", "en"] }).SameAs(stored).ShouldBeTrue("the same languages in other spellings");
        (stored with { DefaultAudioLanguages = ["eng", "srp"] }).SameAs(stored).ShouldBeFalse("the first language found wins");
        (stored with { DefaultSubtitleTrack = TranscodeSettings.NoTrack }).SameAs(stored).ShouldBeFalse();
        (stored with { DefaultAudioTrack = 2 }).SameAs(stored).ShouldBeFalse();
        (stored with { NoDefaultSubtitle = true }).SameAs(stored).ShouldBeFalse();
    }
}

/// <summary>The quality search of Analyse &amp; suggest.</summary>
public sealed class CrfSearchPolicyTests
{
    private static CrfProbe Probe(double crf, double vmaf) => new(crf, vmaf, vmaf - 1, 300_000, 20);

    [Fact]
    public void The_search_bisects_to_the_highest_crf_that_reaches_the_target()
    {
        // A film where VMAF falls by 0.6 per CRF step from 97.4 at CRF 18: the target 95 holds up to CRF 22.
        static double Vmaf(double crf) => 97.4 - ((crf - 18) * 0.6);
        var probes = new List<CrfProbe>();
        for (var next = CrfSearchPolicy.Next(probes, 95, 21); next is { } crf; next = CrfSearchPolicy.Next(probes, 95, 21))
        {
            probes.Add(Probe(crf, Vmaf(crf)));
        }

        probes.Select(p => p.Crf).ShouldBe([21, 24, 22, 23]);
        CrfSearchPolicy.Best(probes, 95)!.Crf.ShouldBe(22);
    }

    [Theory]
    [InlineData("x265", 21, "21 24 27 29 28", 28)] // was 21 24 27 30 28 29 — 30 measured before 28 and 29 as the step past the target
    [InlineData("av1", 18, "18 23 28 33 34 35", 34)] // was 18 23 28 33 38 35 → 33 (34 never measured)
    [InlineData("av1", 36, "36 31 34 35", 34)] // started at x265's answer 28
    public void Each_step_aims_where_the_measured_vmafs_predict_the_target_on_a_real_analysis(string encoder, double start, string expected, double best)
    {
        // A real analysis of a film (VMAF between the measured CRFs on the straight line between them).
        var measured = encoder == "x265"
            ? new SortedDictionary<double, double> { [21] = 98.6, [24] = 97.8, [27] = 96.3, [28] = 95.5, [29] = 94.6, [30] = 93.5 }
            : new SortedDictionary<double, double> { [18] = 98.3, [23] = 97.8, [28] = 96.9, [33] = 95.5, [35] = 94.7, [38] = 93.4 };
        double Vmaf(double crf)
        {
            if (measured.TryGetValue(crf, out var known))
            {
                return known;
            }

            var low = measured.Keys.Last(key => key < crf);
            var high = measured.Keys.First(key => key > crf);
            return measured[low] + ((measured[high] - measured[low]) * (crf - low) / (high - low));
        }

        var range = encoder == "x265" ? CrfSearchPolicy.X265Range : CrfSearchPolicy.Av1Range;
        var probes = new List<CrfProbe>();
        for (var next = CrfSearchPolicy.Next(probes, 95, start, null, range); next is { } crf; next = CrfSearchPolicy.Next(probes, 95, start, null, range))
        {
            probes.Add(Probe(crf, Vmaf(crf)));
        }

        string.Join(" ", probes.Select(p => p.Crf)).ShouldBe(expected);
        CrfSearchPolicy.Best(probes, 95)!.Crf.ShouldBe(best);
    }

    [Fact]
    public void A_target_out_of_reach_steps_down_and_stops_at_the_limit_with_the_best_quality_found()
    {
        var probes = new List<CrfProbe>();
        for (var next = CrfSearchPolicy.Next(probes, 99, 21); next is { } crf; next = CrfSearchPolicy.Next(probes, 99, 21))
        {
            probes.Add(Probe(crf, 90 + ((34 - crf) * 0.1)));
        }

        probes.Count.ShouldBeLessThanOrEqualTo(CrfSearchPolicy.MaximumProbes);
        probes.Select(p => p.Crf).ShouldBe([21, 18, 15, 14]);
        CrfSearchPolicy.Best(probes, 99)!.Crf.ShouldBe(14);
        CrfSearchPolicy.Best([], 95).ShouldBeNull();
    }

    [Fact]
    public void Samples_are_spread_between_the_credits()
    {
        var starts = CrfSearchPolicy.SampleStarts(TimeSpan.FromHours(2), 4, TimeSpan.FromSeconds(10));
        starts.Count.ShouldBe(4);
        starts[0].TotalSeconds.ShouldBeGreaterThan(360);
        starts[^1].TotalSeconds.ShouldBeLessThan(7200 * 0.95);
        CrfSearchPolicy.SampleStarts(TimeSpan.FromSeconds(5), 4, TimeSpan.FromSeconds(10)).ShouldBe([TimeSpan.Zero]);
    }
}
