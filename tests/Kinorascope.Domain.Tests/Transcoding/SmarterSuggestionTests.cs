using Kinorascope.Domain.Transcoding;
using Shouldly;
using Xunit;

namespace Kinorascope.Domain.Tests.Transcoding;

/// <summary>
/// The smarter suggestion of <i>Analyse &amp; suggest</i>: the weakest scene, the balanced point, the aim from
/// the verified encodes and the threshold learned from the user's choices — on real measurements.
/// </summary>
public sealed class SmarterSuggestionTests
{
    private static readonly DateTime Now = new(2026, 10, 22, 12, 0, 0, DateTimeKind.Utc);

    private static readonly SuggestRules Rules = new(95, SuggestRules.DefaultWeakestMargin, SuggestRules.DefaultPerDoubling, SuggestRules.DefaultCeilingAbove, SuggestChoice.Balanced);

    /// <summary>A 1080p film, x265 slow, a real analysis: CRF → (VMAF, weakest sample, film GB).</summary>
    private static readonly (double Crf, double Vmaf, double Weakest, double Gb)[] MeasuredFilm =
        [(20, 97.7, 96.9, 3.67), (23, 96.8, 95.8, 2.25), (26, 95.5, 94.1, 1.56), (27, 94.9, 93.4, 1.43), (29, 93.5, 91.5, 1.25)];

    private static List<SizedProbe> Points((double Crf, double Vmaf, double Weakest, double Gb)[] points) =>
        [.. points.Select(point => new SizedProbe(new CrfProbe(point.Crf, point.Vmaf, point.Weakest, point.Gb * 1e9 / 7200, 20), (long)(point.Gb * 1e9)))];

    private static SizedProbe At(List<SizedProbe> points, double crf) => points.Single(point => Math.Abs(point.Probe.Crf - crf) < 0.01);

    [Fact]
    public void A_crf_reaches_the_target_only_with_its_weakest_sample_above_the_floor_and_its_mean_above_the_aim()
    {
        // A dark film's AV1 31: the mean 95.0 hid a sample at 91.7.
        var hidden = new CrfProbe(31, 95.0, 91.7, 140_000, 111);
        Rules.Reaches(hidden, VideoEncoder.SvtAv1).ShouldBeFalse();
        Rules.WeakestTooLow(hidden, VideoEncoder.SvtAv1).ShouldBeTrue();
        Rules.Score(hidden, VideoEncoder.SvtAv1).ShouldBe(94.7, 0.001);
        (Rules with { WeakestMargin = 4 }).Reaches(hidden, VideoEncoder.SvtAv1).ShouldBeTrue();
        (Rules with { WeakestMargin = 0 }).Reaches(hidden, VideoEncoder.SvtAv1).ShouldBeTrue();

        // The aim from the verified encodes: x265 aims at 95.46, AV1 at the target.
        var aimed = Rules with { Aims = [new EncoderAim(VideoEncoder.X265, 0.46, 13)] };
        var good = new CrfProbe(25, 95.3, 94.0, 180_000, 30);
        aimed.Reaches(good, VideoEncoder.X265).ShouldBeFalse();
        aimed.Reaches(good, VideoEncoder.SvtAv1).ShouldBeTrue();
        aimed.AimFor(VideoEncoder.X265).ShouldBe(95.46, 0.001);
        SuggestRules.Plain(95).Reaches(new CrfProbe(30, 95.0, 80, 1, 1), VideoEncoder.X265).ShouldBeTrue();
    }

    [Fact]
    public void Balancing_moves_to_a_better_crf_while_a_doubling_of_the_file_buys_two_vmaf_and_stops_before_the_ceiling()
    {
        var measured = Points(MeasuredFilm);

        // 26 → 23: +1.3 VMAF for +44 % (2.5 per doubling) — taken; 23 → 20 would be 1.3 per doubling and above 97 anyway.
        var first = BalancePolicy.Next(measured, At(measured, 26), Rules, VideoEncoder.X265, CrfSearchPolicy.X265Range, 0);
        first.MoveTo.ShouldNotBeNull().Probe.Crf.ShouldBe(23);
        BalancePolicy.Next(measured, At(measured, 23), Rules, VideoEncoder.X265, CrfSearchPolicy.X265Range, 0).ShouldBe(BalanceStep.Done);
        BalancePolicy.PerDoubling(At(measured, 26), At(measured, 23)).ShouldNotBeNull().ShouldBe(2.46, 0.01);

        // A stricter user (3 per doubling) keeps the smallest file; a size limit below 23's film keeps it too.
        BalancePolicy.Next(measured, At(measured, 26), Rules with { PerDoubling = 3 }, VideoEncoder.X265, CrfSearchPolicy.X265Range, 0).ShouldBe(BalanceStep.Done);
        BalancePolicy.Next(measured, At(measured, 26), Rules, VideoEncoder.X265, CrfSearchPolicy.X265Range, 2_000_000_000).ShouldBe(BalanceStep.Done);
        BalancePolicy.Next(measured, At(measured, 26), Rules with { PerDoubling = 0 }, VideoEncoder.X265, CrfSearchPolicy.X265Range, 0).ShouldBe(BalanceStep.Done);
    }

    [Fact]
    public void A_step_not_measured_yet_is_measured_first_and_aims_short_of_the_ceiling()
    {
        // The dark film's AV1 (only above 31 measured): 0.3 VMAF per CRF → the ceiling 97 is about 6.7 CRF below — measure 25, not 24.
        List<SizedProbe> av1 = Points([(31, 95.0, 93.0, 1.00), (32, 94.7, 92.8, 0.96), (36, 93.5, 91.5, 0.86)]);
        var step = BalancePolicy.Next(av1, At(av1, 31), Rules, VideoEncoder.SvtAv1, CrfSearchPolicy.Av1Range, 0);
        step.MoveTo.ShouldBeNull();
        step.Measure.ShouldBe(25);

        // At the ceiling nothing more is measured.
        List<SizedProbe> high = Points([(20, 96.9, 95, 3), (21, 96.0, 94, 2.6)]);
        BalancePolicy.Next(high, At(high, 20), Rules, VideoEncoder.X265, CrfSearchPolicy.X265Range, 0).ShouldBe(BalanceStep.Done);
    }

    [Fact]
    public void The_aim_is_what_the_samples_overestimated_in_one_film_of_four_on_the_users_verified_encodes()
    {
        // The user's 22 verified encodes: verified VMAF of the film − what the samples promised.
        double[] x265 = [1.55, -1.31, 1.16, 0.42, 0.88, -0.46, 0.67, -0.75, 0.44, 2.36, 0.55, 1.56, -0.46];
        double[] av1 = [0.35, 1.67, -0.44, 0.31, -1.64, 1.59, -0.9, -0.32, 0.09];
        var encodes = x265.Select((difference, i) => new VerifiedEncode(VideoEncoder.X265, 95, 95 + difference, Now.AddHours(-i)))
            .Concat(av1.Select((difference, i) => new VerifiedEncode(VideoEncoder.SvtAv1, 95, 95 + difference, Now.AddHours(-i - 0.5))))
            .Append(new VerifiedEncode(VideoEncoder.X265, 95.43, 81.85, Now.AddDays(-2))) // a false alarm of the verification: left out
            .ToList();

        var aims = SuggestionLearning.Calibrate(encodes);

        aims.Single(aim => aim.Encoder == VideoEncoder.X265).ShouldBe(new EncoderAim(VideoEncoder.X265, 0.46, 13));
        aims.Single(aim => aim.Encoder == VideoEncoder.SvtAv1).ShouldBe(new EncoderAim(VideoEncoder.SvtAv1, 0.44, 9));
        aims.Single(aim => aim.Encoder == VideoEncoder.QuickSync).Encodes.ShouldBe(22); // none of its own: from all

        // Fewer than five verified encodes: no aim; a large error is capped at +1.5.
        SuggestionLearning.Calibrate(encodes.Take(4)).ShouldBeEmpty();
        SuggestionLearning.Calibrate(Enumerable.Range(0, 6).Select(i => new VerifiedEncode(VideoEncoder.X265, 96, 93, Now.AddHours(-i))))
            .Single(aim => aim.Encoder == VideoEncoder.X265).Offset.ShouldBe(1.5);
        SuggestionLearning.Quantile([3, 1, 2, 4], 0.5).ShouldBe(2.5);
    }

    [Fact]
    public void The_crf_the_user_encoded_shows_the_vmaf_per_doubling_he_pays_and_the_median_of_his_choices_is_learned()
    {
        var suggestion = MeasuredFilmSuggestion();

        // Encoded at 23: paid 2.46 from 26; 20 (97.7) was above the ceiling, never offered — so a little below what he paid.
        SuggestionLearning.ChoiceThreshold(suggestion, suggestion.Settings with { Quality = 23 }).ShouldNotBeNull().ShouldBe(2.21, 0.01);

        // Encoded at the smallest (26): he declined 2.46 — their threshold is above it.
        SuggestionLearning.ChoiceThreshold(suggestion, suggestion.Settings with { Quality = 26 }).ShouldNotBeNull().ShouldBe(2.71, 0.01);

        // Not measured around it, another preset, or a suggestion made by an earlier version: it says nothing.
        SuggestionLearning.ChoiceThreshold(suggestion, suggestion.Settings with { Quality = 35 }).ShouldBeNull();
        SuggestionLearning.ChoiceThreshold(suggestion, suggestion.Settings with { Quality = 23, Preset = X265Preset.Medium }).ShouldBeNull();
        SuggestionLearning.ChoiceThreshold(suggestion with { Rules = null }, suggestion.Settings with { Quality = 23 }).ShouldBeNull();

        // What the samples promised for a CRF between two measured ones.
        SuggestionLearning.Promised(suggestion, suggestion.Settings with { Quality = 24.5 }).ShouldNotBeNull().ShouldBe(96.15, 0.01);
        SuggestionLearning.Promised(suggestion, suggestion.Settings with { Quality = 24.5, Tune = "grain" }).ShouldBeNull();

        SuggestionLearning.Learn([new OwnerChoice(2, Now), new OwnerChoice(1, Now.AddDays(-1)), new OwnerChoice(3, Now.AddDays(-2))]).ShouldBe(((double?)2.0, 3));
        SuggestionLearning.Learn([new OwnerChoice(2, Now), new OwnerChoice(1, Now)]).ShouldBe(((double?)null, 2));
    }

    [Fact]
    public void Another_measured_point_counts_as_accepted_only_when_the_user_chose_it()
    {
        var suggestion = MeasuredFilmSuggestion();
        var settings = suggestion.Settings with { Quality = 26 };

        // The analysis measured the entry's own CRF too (the search starts there): it stays open, so Accept all takes the suggestion.
        SuggestionPolicy.Status(settings, suggestion).ShouldBe(SuggestionStatus.Open);
        SuggestionPolicy.Status(settings, suggestion with { Chosen = new SuggestPoint(VideoEncoder.X265, 26) }).ShouldBe(SuggestionStatus.Accepted);
        SuggestionPolicy.Status(suggestion.Settings, suggestion).ShouldBe(SuggestionStatus.Accepted);

        // The balanced 23 is suggested; the smallest at the target is the other point, and applying it sets its CRF.
        suggestion.Alternative.ShouldNotBeNull().Probe.Crf.ShouldBe(26);
        SuggestionPolicy.Apply(TranscodeSettings.Default, suggestion, suggestion.Alternative).Quality.ShouldBe(26);
        (suggestion with { Smallest = suggestion.Balanced }).Alternative.ShouldBeNull();
    }

    [Fact]
    public void The_ceiling_holds_for_the_film_so_balancing_reaches_the_users_x265_23_on_a_real_run()
    {
        // A real run: their x265 23 had samples of 97.44 and the film came out 96.14 — above the ceiling 97 of the
        // samples, below it in the film (x265 aims +0.45: 97.45).
        var film = Rules with { PerDoubling = 2.27, Aims = [new EncoderAim(VideoEncoder.X265, 0.45, 18), new EncoderAim(VideoEncoder.SvtAv1, 0.78, 10)], FilmCeiling = true };
        (film.CeilingFor(VideoEncoder.X265), film.CeilingFor(VideoEncoder.SvtAv1), (film with { FilmCeiling = false }).CeilingFor(VideoEncoder.X265)).ShouldBe((97.45, 97.78, 97));
        (film with { CeilingAbove = 0 }).CeilingFor(VideoEncoder.X265).ShouldBe(100);
        film.FilmVmaf(new CrfProbe(23, 97.44, 95.92, 1, 1), VideoEncoder.X265).ShouldBe(96.99, 0.001);

        var sampled = Points([(20, 97.88, 96.56, 1.61), (23, 97.44, 95.92, 1.24), (26, 96.62, 95.00, 1.03), (28, 95.71, 94.05, 0.93), (29, 95.13, 93.59, 0.89)]);

        // From 26 the ceiling of the samples stops; the ceiling of the film measures 25 first.
        BalancePolicy.Next(sampled, At(sampled, 26), film with { FilmCeiling = false }, VideoEncoder.X265, CrfSearchPolicy.X265Range, 0).ShouldBe(BalanceStep.Done);
        BalancePolicy.Next(sampled, At(sampled, 26), film, VideoEncoder.X265, CrfSearchPolicy.X265Range, 0).Measure.ShouldBe(25);

        // With 25 measured (97.03, 1.13 GB): 28 → 25 → 23, then the ceiling is reached — a real choice.
        List<SizedProbe> measured = [.. sampled, .. Points([(25, 97.03, 95.5, 1.13)])];
        var current = At(measured, 28);
        while (BalancePolicy.Next(measured, current, film, VideoEncoder.X265, CrfSearchPolicy.X265Range, 0).MoveTo is { } next)
        {
            current = next;
        }

        current.Probe.Crf.ShouldBe(23);
    }

    [Fact]
    public void The_encoders_are_compared_at_their_balanced_points_by_the_quality_of_the_film_for_its_size()
    {
        var rules = Rules with { PerDoubling = 2.27, Aims = [new EncoderAim(VideoEncoder.X265, 0.45, 18), new EncoderAim(VideoEncoder.SvtAv1, 0.78, 10)], FilmCeiling = true };
        static SuggestProbe Balanced(VideoEncoder encoder, double crf, double vmaf, double weakest, double gb) =>
            new(new CrfProbe(crf, vmaf, weakest, gb * 1e9 / 7200, 30), X265Preset.Slow, false, (long)(gb * 1e9), TimeSpan.FromHours(1), true, encoder);

        // A film where AV1 was smaller at the target (34: 1.05 GB against x265 27: 1.10 GB); balanced, x265 23 gives the film 96.68 for 1.55 GB,
        // AV1 28 95.59 for 1.30 GB — x265 by 0.5 VMAF after paying 2.27 for its 19 % bigger file.
        var x265 = Balanced(VideoEncoder.X265, 23, 97.13, 94.66, 1.55);
        var av1 = Balanced(VideoEncoder.SvtAv1, 28, 96.37, 93.50, 1.30);
        BalancePolicy.Choose([av1, x265], rules).ShouldBe(x265);
        BalancePolicy.Value(x265, rules, av1.ExpectedBytes).ShouldBe(96.10, 0.01);
        BalancePolicy.Value(av1, rules, av1.ExpectedBytes).ShouldBe(95.59, 0.01);

        // The dark film: AV1 23 (96.70, 1.45 GB) against x265 23 (96.82, 1.78 GB) — AV1, the encoder the user kept.
        var darkAv1 = Balanced(VideoEncoder.SvtAv1, 23, 96.70, 93.40, 1.45);
        BalancePolicy.Choose([Balanced(VideoEncoder.X265, 23, 96.82, 93.80, 1.78), darkAv1], rules).ShouldBe(darkAv1);

        // The same value: the smaller file.
        var same = Balanced(VideoEncoder.X265, 26, 96.37 + 0.45 - 0.78, 93, 1.30);
        BalancePolicy.Choose([Balanced(VideoEncoder.X265, 25, 96.37 + 0.45 - 0.78 + 2.27, 93, 2.60), same], rules).ShouldBe(same);
        BalancePolicy.Choose([], rules).ShouldBeNull();
    }

    [Fact]
    public void A_choice_of_the_other_encoder_teaches_the_threshold_among_that_encoders_points()
    {
        // A film where AV1 29 was suggested and the user encoded x265 23 — paid 3.06 per doubling from x265 26; 20 (97.88) was above the
        // ceiling, never offered → a little below what he paid.
        var rules = Rules with { Aims = [new EncoderAim(VideoEncoder.X265, 0.46, 13), new EncoderAim(VideoEncoder.SvtAv1, 0.44, 9)] };
        var settings = TranscodeSettings.Default with { Encoder = VideoEncoder.SvtAv1, Quality = 29, Goal = TranscodeGoal.QualityTarget };
        (VideoEncoder Encoder, double Crf, double Vmaf, double Weakest, double Gb)[] points =
        [
            (VideoEncoder.SvtAv1, 29, 96.72, 94.43, 1.03), (VideoEncoder.SvtAv1, 30, 96.60, 94.26, 1.00), (VideoEncoder.SvtAv1, 35, 95.54, 93.06, 0.88),
            (VideoEncoder.X265, 20, 97.88, 96.56, 1.61), (VideoEncoder.X265, 23, 97.44, 95.92, 1.24), (VideoEncoder.X265, 26, 96.62, 95.00, 1.03),
            (VideoEncoder.X265, 28, 95.71, 94.05, 0.93), (VideoEncoder.X265, 29, 95.13, 93.59, 0.89),
        ];
        var results = points.Select(point => new SuggestProbe(new CrfProbe(point.Crf, point.Vmaf, point.Weakest, point.Gb * 1e9 / 7200, 30), settings.Preset, false,
            (long)(point.Gb * 1e9), TimeSpan.FromHours(1), rules.Reaches(new CrfProbe(point.Crf, point.Vmaf, point.Weakest, 0, 0), point.Encoder), point.Encoder)).ToList();
        var suggestion = new TranscodeSuggestion(settings, results[0].Probe, [.. results.Select(result => result.Probe)],
            new TranscodeEstimate(1_030_000_000, TimeSpan.FromHours(1), 30, settings.Preset, true, true), new SegmentMeasurement(30, results[0].Probe.BytesPerSecond, settings.Preset),
            true, TimeSpan.FromMinutes(6), results, 5_870_000_000, 95, true, Now, 4_700_000_000, 536, [VideoEncoder.X265, VideoEncoder.SvtAv1], rules, results[2].Probe,
            results[0].Probe, BalancedPoints: [new SuggestPoint(VideoEncoder.SvtAv1, 29), new SuggestPoint(VideoEncoder.X265, 26)]);

        SuggestionLearning.ChoiceThreshold(suggestion, settings with { Encoder = VideoEncoder.X265, Quality = 23 }).ShouldNotBeNull().ShouldBe(2.76, 0.01);
        suggestion.BalancedOf(VideoEncoder.X265).ShouldNotBeNull().Probe.Crf.ShouldBe(26);
        suggestion.BalancedOf(VideoEncoder.QuickSync).ShouldBeNull();
    }

    private static TranscodeSuggestion MeasuredFilmSuggestion()
    {
        var settings = TranscodeSettings.Default with { Quality = 23, Goal = TranscodeGoal.QualityTarget };
        var results = MeasuredFilm.Select(point => new SuggestProbe(new CrfProbe(point.Crf, point.Vmaf, point.Weakest, point.Gb * 1e9 / 7200, 20), settings.Preset, false,
            (long)(point.Gb * 1e9), TimeSpan.FromHours(2), Rules.Reaches(new CrfProbe(point.Crf, point.Vmaf, point.Weakest, 0, 0), VideoEncoder.X265))).ToList();
        var balanced = results[1].Probe;
        return new TranscodeSuggestion(settings, balanced, [.. results.Select(result => result.Probe)],
            new TranscodeEstimate(2_250_000_000, TimeSpan.FromHours(2), 20, settings.Preset, true, true), new SegmentMeasurement(20, balanced.BytesPerSecond, settings.Preset),
            true, TimeSpan.FromMinutes(20), results, 8_000_000_000, 95, true, Now, 6_400_000_000, 1040, [VideoEncoder.X265], Rules, results[2].Probe, balanced);
    }
}
