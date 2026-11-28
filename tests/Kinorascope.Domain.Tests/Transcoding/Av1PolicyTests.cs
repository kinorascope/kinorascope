using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Transcoding;
using Shouldly;
using Xunit;

namespace Kinorascope.Domain.Tests.Transcoding;

/// <summary>AV1 (SVT-AV1) as a second encoder chosen per film.</summary>
public sealed class Av1PolicyTests
{
    private static readonly DateTime Now = new(2026, 10, 19, 20, 0, 0, DateTimeKind.Utc);

    private static readonly TranscodeSettings Av1 = TranscodeSettings.Default with { Encoder = VideoEncoder.SvtAv1, Quality = 18 };

    private static TranscodeSource Source(HdrFormat hdr = HdrFormat.Sdr, int? dvProfile = null, int height = 1080) =>
        new(@"D:\Movies HD\Redline Hollow (2023)\Redline Hollow (2023).mkv", 6_000_000_000, TimeSpan.FromHours(2), "matroska,webm", 0,
            new VideoStreamInfo("hevc", null, height * 16 / 9, height, 23.976, hdr == HdrFormat.Sdr ? 8 : 10, null, null, null, hdr, dvProfile, dvProfile is null ? null : 1, "16:9",
                "progressive", null),
            null, null, null, [], 0, 0, 12);

    [Fact]
    public void Av1_takes_crf_1_to_63_and_every_rate_control()
    {
        (Av1 with { Quality = 63 }).Validate().IsSuccess.ShouldBeTrue();
        (Av1 with { Quality = 64 }).Validate().Error!.Code.ShouldBe("Transcode.InvalidQuality");
        (Av1 with { Quality = 0 }).Validate().Error!.Code.ShouldBe("Transcode.InvalidQuality");
        (TranscodeSettings.Default with { Quality = 52 }).Validate().Error!.Code.ShouldBe("Transcode.InvalidQuality");
        (Av1 with { RateControl = RateControlMode.TargetSize, TargetSizeBytes = 2_000_000_000 }).Validate().IsSuccess.ShouldBeTrue();
        (Av1 with { RateControl = RateControlMode.CappedCrf, VbvMaxrateKbps = 8000, VbvBufsizeKbps = 16000 }).Validate().IsSuccess.ShouldBeTrue();
        (TranscodeSettings.Default with { Encoder = (VideoEncoder)9 }).Validate().Error!.Code.ShouldBe("Transcode.UnknownEncoder");
        TranscodeSettings.MaximumQualityFor(VideoEncoder.SvtAv1).ShouldBe(63);
        TranscodeSettings.MaximumQualityFor(VideoEncoder.X265).ShouldBe(51);
    }

    [Fact]
    public void The_goals_map_onto_av1s_finer_scale_and_back()
    {
        // x265 21 (balanced 1080p) ≈ AV1 18 at the same VMAF; each x265 step = 2.5 AV1 steps (a real
        // grainy 1080p film reached VMAF 95 at x265 27 / AV1 35, a dark 1080p film at 26.7 / 32.7, a clean 720p episode at 23.9 / 25).
        QualityPolicy.QualityFor(TranscodeGoal.Balanced, ResolutionClass.Fhd1080, VideoEncoder.SvtAv1).ShouldBe(18);
        QualityPolicy.QualityFor(TranscodeGoal.Smaller, ResolutionClass.Fhd1080, VideoEncoder.SvtAv1).ShouldBe(23);
        QualityPolicy.QualityFor(TranscodeGoal.BestQuality, ResolutionClass.Fhd1080, VideoEncoder.SvtAv1).ShouldBe(16);
        QualityPolicy.QualityFor(TranscodeGoal.Balanced, ResolutionClass.Uhd2160, VideoEncoder.SvtAv1).ShouldBe(23);
        QualityPolicy.QualityFor(TranscodeGoal.Balanced, ResolutionClass.Fhd1080, VideoEncoder.QuickSync).ShouldBe(18);
        QualityPolicy.ToX265Crf(18, VideoEncoder.SvtAv1).ShouldBe(21);
        QualityPolicy.ToX265Crf(35, VideoEncoder.SvtAv1).ShouldBe(27.8, 0.001);
        QualityPolicy.Convert(24, VideoEncoder.X265, VideoEncoder.SvtAv1).ShouldBe(26);
        QualityPolicy.Convert(26, VideoEncoder.SvtAv1, VideoEncoder.X265).ShouldBe(24);
        QualityPolicy.Av1CrfFor(10).ShouldBe(1);
        QualityPolicy.Convert(21, VideoEncoder.X265, VideoEncoder.X265).ShouldBe(21);
        QualityPolicy.Av1CrfFor(80).ShouldBe(63);
    }

    [Theory]
    [InlineData(X265Preset.VerySlow, 2)]
    [InlineData(X265Preset.Slower, 3)]
    [InlineData(X265Preset.Slow, 4)]
    [InlineData(X265Preset.Medium, 6)]
    [InlineData(X265Preset.Fast, 8)]
    public void Each_speed_maps_to_an_svt_av1_preset(X265Preset speed, int preset)
    {
        QualityPolicy.SvtAv1Preset(speed).ShouldBe(preset);
        QualityPolicy.SpeedName(VideoEncoder.SvtAv1, speed).ShouldBe($"preset {preset}");
    }

    [Fact]
    public void Av1_cannot_keep_dolby_vision_or_hdr10_plus_and_falls_back_to_the_hdr10_base()
    {
        var all = new HdrCapabilities(true, true, true);
        var dv = TranscodePlanner.Plan(Source(HdrFormat.DolbyVision, 8, 2160), Av1, all).Value;
        dv.Hdr.Mode.ShouldBe(HdrMode.FallBack);
        dv.Hdr.WritesDolbyVision.ShouldBeFalse();
        dv.Vbv.ShouldBeNull();
        dv.Notes.ShouldContain(note => note.Contains("AV1", StringComparison.Ordinal));

        var hdr10 = TranscodePlanner.Plan(Source(HdrFormat.Hdr10, height: 2160), Av1, all).Value;
        hdr10.Hdr.BaseFormat.ShouldBe(HdrFormat.Hdr10);
        hdr10.Notes.ShouldBeEmpty();

        // A bitrate is one pass with SVT-AV1 (FFmpeg's wrapper has no two-pass).
        TranscodePlanner.Plan(Source(), Av1 with { RateControl = RateControlMode.Bitrate, VideoBitrateKbps = 3000 }, all).Value.IsTwoPass.ShouldBeFalse();
        TranscodePlanner.Plan(Source(), TranscodeSettings.Default with { RateControl = RateControlMode.Bitrate, VideoBitrateKbps = 3000 }, all).Value.IsTwoPass.ShouldBeTrue();
    }

    [Fact]
    public void The_estimate_expects_av1_faster_and_smaller_than_x265_at_the_same_quality()
    {
        var none = new HdrCapabilities(false, false, false);
        var x265 = EstimatePolicy.Estimate(TranscodePlanner.Plan(Source(), TranscodeSettings.Default, none).Value, 2);
        var av1 = EstimatePolicy.Estimate(TranscodePlanner.Plan(Source(), Av1, none).Value, 2);

        av1.ExpectedFps.ShouldBe(x265.ExpectedFps * 2.5, 0.01);
        ((double)av1.ExpectedBytes / x265.ExpectedBytes).ShouldBe(0.85, 0.02);

        // The budget picks AV1's preset 4 (never slower by itself): 16 fps x265 slow at 1080p → 40 fps; only a very slow PC gets preset 6.
        av1.SuggestedPreset.ShouldBe(X265Preset.Slow);
        SpeedPolicy.ChooseForBudget(4, 23.976, 2, VideoEncoder.SvtAv1).ShouldBe(X265Preset.Medium);
        x265.SuggestedPreset.ShouldBe(X265Preset.Slow);

        // A measured AV1 speed converts within AV1's presets.
        SpeedPolicy.EstimateFps(50, X265Preset.Slow, X265Preset.Medium, VideoEncoder.SvtAv1).ShouldBe(86, 0.01);
        SpeedPolicy.X265SlowFps(50, X265Preset.Slow, VideoEncoder.SvtAv1).ShouldBe(20, 0.01);
    }

    [Fact]
    public void The_search_runs_in_each_encoders_own_range()
    {
        var range = CrfSearchPolicy.RangeFor(VideoEncoder.SvtAv1);
        (range.Minimum, range.Maximum, range.Step).ShouldBe((10, 55, 5));
        CrfSearchPolicy.RangeFor(VideoEncoder.QuickSync).ShouldBe(CrfSearchPolicy.X265Range);

        CrfSearchPolicy.Next([], 95, 30, null, range).ShouldBe(30);
        CrfSearchPolicy.Next([new CrfProbe(30, 96, 95, 1, 1)], 95, 30, null, range).ShouldBe(35);
        CrfSearchPolicy.Next([new CrfProbe(30, 94, 93, 1, 1)], 95, 30, null, range).ShouldBe(25);
        CrfSearchPolicy.Next([new CrfProbe(12, 94, 93, 1, 1)], 95, 12, null, range).ShouldBe(10);
        CrfSearchPolicy.Next([new CrfProbe(30, 96, 95, 1, 1), new CrfProbe(35, 94, 93, 1, 1)], 95, 30, null, range).ShouldBe(33); // where the line between them crosses 95, half up
        CrfSearchPolicy.RemainingProbes([], 95, null, range).Likely.ShouldBe(5);

        // x265 keeps its range when nothing is given.
        CrfSearchPolicy.Next([], 95, 50).ShouldBe(34);
    }

    [Fact]
    public void Each_encoder_names_its_encode_and_the_name_follows_a_changed_encoder()
    {
        // the suffix comes from the encoder — no setting; Quick Sync is hardware HEVC, not x265.
        OutputNamingPolicy.SuffixFor(VideoEncoder.X265).ShouldBe(" [x265]");
        OutputNamingPolicy.SuffixFor(VideoEncoder.SvtAv1).ShouldBe(" [AV1]");
        OutputNamingPolicy.SuffixFor(VideoEncoder.QuickSync).ShouldBe(" [HEVC]");

        OutputNamingPolicy.ForEncoder(@"D:\Encodes\Redline Hollow (2023)\Redline Hollow (2023) [x265].mkv", VideoEncoder.SvtAv1).ShouldBe(@"D:\Encodes\Redline Hollow (2023)\Redline Hollow (2023) [AV1].mkv");
        OutputNamingPolicy.ForEncoder(@"D:\Encodes\Redline Hollow (2023)\Redline Hollow (2023) [AV1].mkv", VideoEncoder.X265).ShouldBe(@"D:\Encodes\Redline Hollow (2023)\Redline Hollow (2023) [x265].mkv");
        OutputNamingPolicy.ForEncoder(@"D:\Encodes\Redline Hollow (2023) [AV1].mkv", VideoEncoder.QuickSync).ShouldBe(@"D:\Encodes\Redline Hollow (2023) [HEVC].mkv");
        OutputNamingPolicy.ForEncoder(@"D:\Encodes\Redline Hollow (2023) [mine].mkv", VideoEncoder.SvtAv1).ShouldBe(@"D:\Encodes\Redline Hollow (2023) [mine].mkv");
        OutputNamingPolicy.ForEncoder(@"D:\Encodes\Redline Hollow (2023) [x265].mkv", VideoEncoder.X265).ShouldBe(@"D:\Encodes\Redline Hollow (2023) [x265].mkv");
    }

    [Fact]
    public void Both_encoders_are_tried_unless_the_user_chose_one_and_quick_sync_stays_alone()
    {
        SuggestionPolicy.EncodersToTry(VideoEncoder.X265, SuggestEncoders.Both).ShouldBe([VideoEncoder.X265, VideoEncoder.SvtAv1]);
        SuggestionPolicy.EncodersToTry(VideoEncoder.SvtAv1, SuggestEncoders.Both).ShouldBe([VideoEncoder.SvtAv1, VideoEncoder.X265]);
        SuggestionPolicy.EncodersToTry(VideoEncoder.X265, SuggestEncoders.Av1).ShouldBe([VideoEncoder.SvtAv1]);
        SuggestionPolicy.EncodersToTry(VideoEncoder.SvtAv1, SuggestEncoders.X265).ShouldBe([VideoEncoder.X265]);
        SuggestionPolicy.EncodersToTry(VideoEncoder.QuickSync, SuggestEncoders.Both).ShouldBe([VideoEncoder.QuickSync]);
    }

    [Fact]
    public void The_smaller_file_at_the_target_wins_otherwise_the_best_quality_that_fits()
    {
        static SuggestProbe Point(VideoEncoder encoder, double vmaf, long bytes) =>
            new(new CrfProbe(30, vmaf, vmaf - 1, 1, 1), X265Preset.Slow, false, bytes, TimeSpan.FromHours(1), vmaf >= 95, encoder);

        var x265 = Point(VideoEncoder.X265, 95.2, 4_000_000_000);
        var av1 = Point(VideoEncoder.SvtAv1, 95.1, 3_300_000_000);
        SuggestionPolicy.ChooseEncoder([x265, av1], 95, 4_800_000_000).ShouldBe(av1);

        // AV1 misses the target, x265 reaches it: x265 wins although AV1 is smaller.
        var av1Missed = Point(VideoEncoder.SvtAv1, 94.0, 3_000_000_000);
        SuggestionPolicy.ChooseEncoder([x265, av1Missed], 95, 4_800_000_000).ShouldBe(x265);

        // Neither reaches the target within the limit: the best quality that fits.
        var x265Missed = Point(VideoEncoder.X265, 94.5, 4_500_000_000);
        SuggestionPolicy.ChooseEncoder([x265Missed, av1Missed], 95, 4_800_000_000).ShouldBe(x265Missed);

        // Nothing fits: the smallest file.
        SuggestionPolicy.ChooseEncoder([x265, av1], 95, 1_000_000_000).ShouldBe(av1);
    }

    [Fact]
    public void A_later_encoder_starts_at_the_earlier_answer_and_stays_under_its_size()
    {
        // A film where x265 found CRF 28; AV1 was searched from 18 up to 33 — 18, 23 and 28 could never win.
        static SuggestProbe Found(VideoEncoder encoder, double crf, double vmaf, long bytes) =>
            new(new CrfProbe(crf, vmaf, vmaf - 2, 1, 1), X265Preset.Slow, false, bytes, TimeSpan.FromHours(1), vmaf >= 95, encoder);

        SuggestionPolicy.LaterSearch([Found(VideoEncoder.X265, 28, 95.5, 2_600_000_000)], VideoEncoder.SvtAv1, 18, 95, 4_800_000_000)
            .ShouldBe((36d, 2_600_000_000L)); // 18 + 7 × 2.5 = 35.5
        SuggestionPolicy.LaterSearch([Found(VideoEncoder.SvtAv1, 33, 95.5, 2_300_000_000)], VideoEncoder.X265, 21, 95, 0).ShouldBe((27d, 2_300_000_000L));

        // An earlier answer below the target, or over the required saving, bounds nothing: the encoder's own start and the limit.
        SuggestionPolicy.LaterSearch([Found(VideoEncoder.X265, 28, 94.1, 2_600_000_000)], VideoEncoder.SvtAv1, 18, 95, 4_800_000_000).ShouldBe((18d, 4_800_000_000L));
        SuggestionPolicy.LaterSearch([Found(VideoEncoder.X265, 20, 96.0, 5_000_000_000)], VideoEncoder.SvtAv1, 18, 95, 4_800_000_000).ShouldBe((18d, 4_800_000_000L));
        SuggestionPolicy.LaterSearch([], VideoEncoder.SvtAv1, 18, 95, 0).ShouldBe((18d, 0L));
    }

    [Fact]
    public void A_suggestion_of_both_encoders_holds_for_either_and_names_what_the_other_reached()
    {
        var measured = TranscodeSettings.Default with { Quality = 21 };
        var x265Best = new SuggestProbe(new CrfProbe(23, 95.3, 94, 300_000, 20), X265Preset.Slow, false, 2_200_000_000, TimeSpan.FromHours(2), true);
        var av1Best = new SuggestProbe(new CrfProbe(34, 95.2, 94, 250_000, 50), X265Preset.Slow, false, 1_800_000_000, TimeSpan.FromHours(1), true, VideoEncoder.SvtAv1);
        var av1Failed = new SuggestProbe(new CrfProbe(36, 94.1, 93, 220_000, 52), X265Preset.Slow, false, 1_600_000_000, TimeSpan.FromHours(1), false, VideoEncoder.SvtAv1);
        var suggestion = new TranscodeSuggestion(measured with { Encoder = VideoEncoder.SvtAv1, Quality = 34, Goal = TranscodeGoal.QualityTarget }, av1Best.Probe,
            [av1Best.Probe, av1Failed.Probe], new TranscodeEstimate(1_800_000_000, TimeSpan.FromHours(1), 50, X265Preset.Slow, true, true),
            new SegmentMeasurement(50, 250_000, X265Preset.Slow), true, TimeSpan.FromMinutes(12), [x265Best, av1Best, av1Failed], 6_000_000_000, 95, false, Now, 4_800_000_000, 1080,
            [VideoEncoder.X265, VideoEncoder.SvtAv1]);

        suggestion.TriedEncoders.ShouldBe([VideoEncoder.X265, VideoEncoder.SvtAv1]);
        suggestion.BestOf(VideoEncoder.X265).ShouldBe(x265Best);
        suggestion.BestOf(VideoEncoder.SvtAv1).ShouldBe(av1Best);
        suggestion.BestOf(VideoEncoder.QuickSync).ShouldBeNull();
        suggestion.IsBest(av1Best).ShouldBeTrue();
        suggestion.IsBest(x265Best).ShouldBeFalse();

        // The entry still on x265 (or switched to AV1 by hand) keeps the suggestion open; Quick Sync was not measured.
        SuggestionPolicy.Status(measured, suggestion).ShouldBe(SuggestionStatus.Open);
        SuggestionPolicy.Status(measured with { Encoder = VideoEncoder.SvtAv1, Quality = 30 }, suggestion).ShouldBe(SuggestionStatus.Open);
        SuggestionPolicy.Status(measured with { Encoder = VideoEncoder.QuickSync }, suggestion).ShouldBe(SuggestionStatus.Outdated);
        SuggestionPolicy.Status(measured with { Preset = X265Preset.Medium }, suggestion).ShouldBe(SuggestionStatus.Outdated);

        // Accepting switches the encoder; a suggestion of one encoder stays bound to it.
        var accepted = SuggestionPolicy.Apply(measured, suggestion);
        (accepted.Encoder, accepted.Quality).ShouldBe((VideoEncoder.SvtAv1, 34));
        SuggestionPolicy.Status(accepted, suggestion).ShouldBe(SuggestionStatus.Accepted);
        SuggestionPolicy.Status(accepted, suggestion with { Encoders = null }).ShouldBe(SuggestionStatus.Accepted);
        SuggestionPolicy.Status(measured, suggestion with { Encoders = null }).ShouldBe(SuggestionStatus.Outdated);

        // An AV1-only analysis of an x265 entry is open: accepting switches to AV1.
        SuggestionPolicy.Status(measured, suggestion with { Encoders = [VideoEncoder.SvtAv1] }).ShouldBe(SuggestionStatus.Open);
    }
}
