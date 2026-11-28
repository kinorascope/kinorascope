using Kinorascope.Domain.Common;
using Kinorascope.Domain.Transcoding;
using Shouldly;
using Xunit;

namespace Kinorascope.Domain.Tests.Transcoding;

/// <summary>A stored suggestion of <em>Analyse &amp; suggest</em> and how it is accepted.</summary>
public sealed class SuggestionPolicyTests
{
    private static readonly DateTime Now = new(2026, 10, 18, 12, 0, 0, DateTimeKind.Utc);

    /// <summary>Builds a suggestion measured with the given settings at CRF 23.</summary>
    internal static TranscodeSuggestion Suggestion(TranscodeSettings measured, long expectedBytes = 2_000_000_000, long sourceBytes = 6_000_000_000)
    {
        var best = new CrfProbe(23, 95.4, 93.6, 250_000, 21);
        var probes = new[] { new CrfProbe(20, 97.1, 95.5, 400_000, 20), best, new CrfProbe(26, 93.2, 90.9, 160_000, 22) };
        var results = probes.Select(probe => new SuggestProbe(probe, measured.Preset, false, (long)(probe.BytesPerSecond * 7200), TimeSpan.FromHours(2), probe.Vmaf >= 95)).ToList();
        return new TranscodeSuggestion(measured with { Quality = 23, Goal = TranscodeGoal.QualityTarget }, best, probes,
            new TranscodeEstimate(expectedBytes, TimeSpan.FromHours(2), 21, measured.Preset, true, true), new SegmentMeasurement(21, 250_000, measured.Preset), true,
            TimeSpan.FromMinutes(9), results, sourceBytes, 95, false, Now);
    }

    [Fact]
    public void A_suggestion_is_open_until_its_crf_is_used_and_outdated_when_the_video_settings_change()
    {
        var current = TranscodeSettings.Default with { Quality = 20 };
        var suggestion = Suggestion(current);

        SuggestionPolicy.Status(current, null).ShouldBe(SuggestionStatus.None);
        SuggestionPolicy.Status(current, suggestion).ShouldBe(SuggestionStatus.Open);

        // Audio, languages and the way the quality is reached do not matter; the preset, tune or HDR handling do.
        SuggestionPolicy.Status(current with { Audio = AudioHandling.KeepAll, ExcludedAudioLanguages = ["srp"] }, suggestion).ShouldBe(SuggestionStatus.Open);
        SuggestionPolicy.Status(current with { RateControl = RateControlMode.TargetSize, TargetSizeBytes = 2_300_000_000 }, suggestion).ShouldBe(SuggestionStatus.Open);
        SuggestionPolicy.Status(current with { Preset = X265Preset.Medium }, suggestion).ShouldBe(SuggestionStatus.Outdated);
        SuggestionPolicy.Status(current with { Tune = "grain" }, suggestion).ShouldBe(SuggestionStatus.Outdated);
        SuggestionPolicy.Status(current with { DynamicHdr = DynamicHdrHandling.FallBackToHdr10 }, suggestion).ShouldBe(SuggestionStatus.Outdated);

        SuggestionPolicy.Status(current with { Quality = 23 }, suggestion).ShouldBe(SuggestionStatus.Accepted);
    }

    [Fact]
    public void Accepting_sets_the_measured_crf_with_a_quality_target_and_keeps_the_other_settings()
    {
        var current = TranscodeSettings.Default with
        {
            Quality = 20,
            RateControl = RateControlMode.TargetSize,
            TargetSizeBytes = 2_300_000_000,
            Audio = AudioHandling.KeepAll,
            ExcludedSubtitleLanguages = ["ger"],
            VerifyWithVmaf = false,
        };
        var suggestion = Suggestion(TranscodeSettings.Default with { Quality = 20 });

        var accepted = SuggestionPolicy.Apply(current, suggestion);

        accepted.Quality.ShouldBe(23);
        accepted.Goal.ShouldBe(TranscodeGoal.QualityTarget);
        accepted.RateControl.ShouldBe(RateControlMode.Crf);
        accepted.TargetSizeBytes.ShouldBeNull();
        accepted.Audio.ShouldBe(AudioHandling.KeepAll);
        accepted.ExcludedSubtitleLanguages.ShouldBe(["ger"]);
        accepted.VerifyWithVmaf.ShouldBeFalse();
        SuggestionPolicy.Status(accepted, suggestion).ShouldBe(SuggestionStatus.Accepted);
    }

    [Fact]
    public void A_suggestion_knows_its_saving_and_its_best_probe_by_value()
    {
        var suggestion = Suggestion(TranscodeSettings.Default, expectedBytes: 2_000_000_000, sourceBytes: 6_000_000_000);
        suggestion.SizeChangePercent.ShouldBe(-66.7, 0.1);
        suggestion.SavesHardlyAnything.ShouldBeFalse();
        Suggestion(TranscodeSettings.Default, expectedBytes: 5_800_000_000).SavesHardlyAnything.ShouldBeTrue();

        // After a round trip through JSON the best probe is another object with the same values.
        var copy = suggestion.Results[1] with { Probe = suggestion.Results[1].Probe with { } };
        suggestion.IsBest(copy).ShouldBeTrue();
        suggestion.IsBest(suggestion.Results[0]).ShouldBeFalse();
        suggestion.IsBest(copy with { IsSpeedComparison = true }).ShouldBeFalse();
    }

    [Fact]
    public void The_search_never_lowers_the_crf_below_a_film_that_would_be_too_big()
    {
        // A film of 8.5 GB: CRF 21 → VMAF 92.9 at 5.27 GB; 20 % saving → at most 6.8 GB.
        const long limit = 6_800_000_000;
        var at21 = new SizedProbe(new CrfProbe(21, 92.9, 87.7, 0, 13.4), 5_270_000_000);
        CrfSearchPolicy.LowestCrfWithin([at21], limit).ShouldBe(20);
        CrfSearchPolicy.Next([at21.Probe], 95, 21, 20).ShouldBe(20);

        var at20 = new SizedProbe(new CrfProbe(20, 93.6, 88.9, 0, 12.6), 6_200_000_000);
        CrfSearchPolicy.LowestCrfWithin([at21, at20], limit).ShouldBe(20);
        CrfSearchPolicy.Next([at21.Probe, at20.Probe], 95, 21, 20).ShouldBeNull();

        // The target is out of reach within the limit: the best quality that fits is suggested.
        CrfSearchPolicy.Choose([at21, at20], 95, limit).ShouldBe(at20);

        // A CRF measured over the limit: nothing at or below it is tried; here it also missed the target, so nothing is left to try.
        var at18 = new SizedProbe(new CrfProbe(18, 94.7, 90.5, 0, 10.6), 9_950_000_000);
        CrfSearchPolicy.LowestCrfWithin([at21, at18], limit).ShouldBe(20);
        CrfSearchPolicy.Next([at21.Probe, at18.Probe], 95, 21, 20).ShouldBeNull();
        CrfSearchPolicy.Choose([at21, at18], 95, limit).ShouldBe(at21);

        // Passing only over the limit (CRF 16): the bisection between the limit and the failing CRF goes on above the limit.
        var at16 = new SizedProbe(new CrfProbe(16, 95.7, 92.1, 0, 9.4), 13_720_000_000);
        CrfSearchPolicy.Next([at21.Probe, at16.Probe], 95, 21, CrfSearchPolicy.LowestCrfWithin([at21, at16], limit)).ShouldBe(20);

        // Without a limit, or far from it, the search is the plain bisection.
        CrfSearchPolicy.LowestCrfWithin([at21], 0).ShouldBeNull();
        CrfSearchPolicy.Next([at21.Probe], 95, 21, CrfSearchPolicy.LowestCrfWithin([at21], 20_000_000_000)).ShouldBe(18);
    }

    [Fact]
    public void A_film_that_does_not_get_small_enough_is_not_suggested_for_encoding()
    {
        var settings = TranscodeSettings.Default;
        var limit = SuggestionPolicy.SizeLimit(8_500_000_000, 20);
        limit.ShouldBe(6_800_000_000);
        SuggestionPolicy.SizeLimit(8_500_000_000, 0).ShouldBe(8_500_000_000);

        var reached = Suggestion(settings, expectedBytes: 2_000_000_000) with { SizeLimitBytes = 4_800_000_000 };
        (reached.FitsSizeLimit, reached.IsRecommended, reached.MissedBecauseOfSize, reached.MinimumSavingPercent).ShouldBe((true, true, false, 20));

        var smaller = reached with { ReachedTarget = false };
        (smaller.FitsSizeLimit, smaller.IsRecommended, smaller.MissedBecauseOfSize).ShouldBe((true, false, true));

        var tooBig = Suggestion(settings, expectedBytes: 5_500_000_000) with { SizeLimitBytes = 4_800_000_000 };
        (tooBig.FitsSizeLimit, tooBig.IsRecommended).ShouldBe((false, false));

        // Stored before the limit existed: only a film that would hardly get smaller is refused (the +39 % suggestion).
        var old = Suggestion(settings, expectedBytes: 8_340_000_000);
        old.SizeLimitBytes.ShouldBe(0);
        old.FitsSizeLimit.ShouldBeFalse();
    }

    [Fact]
    public void Only_a_waiting_entry_takes_a_suggestion_and_it_stays_through_changed_settings()
    {
        var entry = TranscodeEntry.Queue(MediaItemId.New(), "Bramblewood (2015)", @"D:\Movies HD\Bramblewood (2015)\Bramblewood (2015).mkv", 5_900_000_000, Now, "720p H.264",
            TranscodeSettings.Default with { Quality = 20 }, @"G:\Encodes\Bramblewood (2015) [x265].mkv", [], 1, Now).Value;
        entry.SuggestionStatus.ShouldBe(SuggestionStatus.None);

        entry.RecordSuggestion(Suggestion(entry.Settings), Now).IsSuccess.ShouldBeTrue();
        entry.SuggestionStatus.ShouldBe(SuggestionStatus.Open);

        entry.ChangeSettings(entry.Settings with { Preset = X265Preset.Slower }, entry.OutputPath, [], Now).IsSuccess.ShouldBeTrue();
        entry.Suggestion.ShouldNotBeNull();
        entry.SuggestionStatus.ShouldBe(SuggestionStatus.Outdated);

        entry.Start(@"F:\KinorascopeData\logs\encodes\x.log", Now);
        entry.RecordSuggestion(Suggestion(entry.Settings), Now).Error!.Code.ShouldBe("Transcode.NotWaiting");
    }

    [Fact]
    public void A_point_of_a_stopped_analysis_sets_its_encoder_crf_and_speed_with_a_quality_target()
    {
        // A long film of the user's: x265 slow CRF 29 measured, the AV1 search stopped; the entry was on medium for the time budget.
        var current = TranscodeSettings.Default with
        {
            Goal = TranscodeGoal.TargetSize,
            RateControl = RateControlMode.TargetSize,
            TargetSizeBytes = 9_000_000_000,
            Quality = 23,
            Preset = X265Preset.Medium,
            Audio = AudioHandling.KeepAll,
            TrackChoices = [new TrackChoice(2, TrackAction.Drop)],
        };
        var analysed = current with { Preset = X265Preset.Slow, Tune = "grain", DynamicHdr = DynamicHdrHandling.FallBackToHdr10 };
        var point = new SuggestProbe(new CrfProbe(29, 96.3, 92.7, 750_000, 5.8), X265Preset.Slow, false, 8_180_000_000, TimeSpan.FromHours(13.9), true);

        var applied = SuggestionPolicy.ApplyStopped(current, analysed, point);

        applied.Goal.ShouldBe(TranscodeGoal.QualityTarget);
        applied.Encoder.ShouldBe(VideoEncoder.X265);
        applied.Quality.ShouldBe(29);
        applied.Preset.ShouldBe(X265Preset.Slow);
        applied.RateControl.ShouldBe(RateControlMode.Crf);
        applied.TargetSizeBytes.ShouldBeNull();
        applied.Tune.ShouldBe("grain");
        applied.DynamicHdr.ShouldBe(DynamicHdrHandling.FallBackToHdr10);
        applied.Audio.ShouldBe(AudioHandling.KeepAll);
        applied.TrackChoices.ShouldBe([new TrackChoice(2, TrackAction.Drop)]);
        applied.CopyVideo.ShouldBeFalse();
        applied.Validate().IsSuccess.ShouldBeTrue();

        // An AV1 point takes its own encoder and CRF scale; a capped CRF stays capped.
        var av1 = point with { Probe = new CrfProbe(40, 95.9, 92.4, 600_000, 9.1), Encoder = VideoEncoder.SvtAv1 };
        var capped = SuggestionPolicy.ApplyStopped(current, analysed with { RateControl = RateControlMode.CappedCrf, VbvMaxrateKbps = 40_000, VbvBufsizeKbps = 40_000 }, av1);
        capped.Encoder.ShouldBe(VideoEncoder.SvtAv1);
        capped.Quality.ShouldBe(40);
        capped.RateControl.ShouldBe(RateControlMode.CappedCrf);
        capped.VbvMaxrateKbps.ShouldBe(40_000);
    }
}
