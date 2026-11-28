using Kinorascope.Domain.Analysis;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Common;
using Shouldly;
using Xunit;

namespace Kinorascope.Domain.Tests.Analysis;

public sealed class ScoringTests
{
    [Theory]
    [InlineData(5.74, 57)]
    [InlineData(5.75, 58)]
    [InlineData(0.0, 0)]
    [InlineData(10.0, 100)]
    public void Quality_score_rounds_to_tenths(double value, int tenths) =>
        QualityScore.From(value).Tenths.ShouldBe(tenths);

    [Fact]
    public void Quality_score_validates_and_formats()
    {
        Should.Throw<DomainException>(() => QualityScore.From(10.1));
        QualityScore.Clamp(12).ShouldBe(QualityScore.Maximum);
        QualityScore.Clamp(-1).ShouldBe(QualityScore.Minimum);
        QualityScore.FromTenths(57).ToString().ShouldBe("5.7");
        (QualityScore.FromTenths(57) < QualityScore.FromTenths(58)).ShouldBeTrue();
    }

    [Fact]
    public void Technical_score_orders_hd_library_as_expected()
    {
        var policy = TechnicalScoringPolicy.Default;
        var divx = policy.Score(TestData.DivxProfile());
        var hd720 = policy.Score(new TechnicalProfile("mkv", TimeSpan.FromHours(2), 5_000_000,
            TestData.Video("h264", 1280, 534, 23.976, 8, HdrFormat.Sdr), [], 0));
        var fhd = policy.Score(TestData.Av1FullHdProfile());
        var uhdSdr = policy.Score(new TechnicalProfile("mkv", TimeSpan.FromHours(2), 18_000_000,
            TestData.Video("hevc", 3840, 1600, 23.976, 8, HdrFormat.Sdr), [], 0));
        var uhdHdr = policy.Score(TestData.UhdHdr10Profile());

        divx.ShouldBeLessThan(hd720);
        hd720.ShouldBeLessThan(fhd);
        fhd.ShouldBeLessThan(uhdSdr);
        uhdSdr.ShouldBeLessThan(uhdHdr);
    }

    [Fact]
    public void Starved_uhd_encode_is_penalised()
    {
        var policy = TechnicalScoringPolicy.Default;

        var starved = policy.Score(TestData.UhdHdr10Profile(bitrate: 5_000_000));
        var healthy = policy.Score(TestData.UhdHdr10Profile(bitrate: 25_000_000));

        (healthy.Value - starved.Value).ShouldBeGreaterThanOrEqualTo(1.0);
    }

    [Fact]
    public void A_verified_re_encode_is_not_penalised_for_few_bits_per_pixel()
    {
        var policy = TechnicalScoringPolicy.Default;
        // A 720p x265 encode of an easy film: 522 kbit/s ≈ 0.032 bits per pixel (× 1.5 for HEVC is still under 0.06).
        var lean = HevcHd720(522_000);

        policy.Score(lean).ShouldBe(QualityScore.From(6.3));
        policy.Score(lean, 95.6).ShouldBe(QualityScore.From(7.3));
        policy.Score(lean, TechnicalScoringPolicy.VerifiedVmafFloor).ShouldBe(QualityScore.From(7.3));
        policy.Score(lean, 89.9).ShouldBe(policy.Score(lean));
        policy.Score(lean, null).ShouldBe(policy.Score(lean));
    }

    [Fact]
    public void A_verified_re_encode_keeps_the_bonus_for_many_bits_per_pixel()
    {
        var policy = TechnicalScoringPolicy.Default;
        var rich = HevcHd720(3_500_000);

        policy.Score(rich, 96.0).ShouldBe(policy.Score(rich));
        policy.Score(rich).ShouldBe(QualityScore.From(7.7));
    }

    [Fact]
    public void Verified_encodes_are_found_by_their_exact_size()
    {
        var encodes = VerifiedEncodes.From([(812_345_678, 95.6), (1_298_765_432, 96.3), (812_345_678, 94.1)]);

        encodes.Count.ShouldBe(2);
        encodes.VmafOf(812_345_678).ShouldBe(94.1); // the same size twice: the lower measurement counts
        encodes.VmafOf(1_298_765_432).ShouldBe(96.3);
        encodes.VmafOf(1_298_765_433).ShouldBeNull();
        VerifiedEncodes.None.VmafOf(812_345_678).ShouldBeNull();
        Should.Throw<DomainException>(() => VerifiedEncodes.From([(0, 95.0)]));
        Should.Throw<DomainException>(() => VerifiedEncodes.From([(1000, 100.5)]));
    }

    [Fact]
    public void Tier_bands_classify_scores()
    {
        var bands = TierBands.Default;

        bands.Classify(QualityScore.From(1.9)).ShouldBe(QualityTier.Unwatchable);
        bands.Classify(QualityScore.From(2.0)).ShouldBe(QualityTier.Bad);
        bands.Classify(QualityScore.From(5.4)).ShouldBe(QualityTier.Poor);
        bands.Classify(QualityScore.From(5.5)).ShouldBe(QualityTier.Standard);
        bands.Classify(QualityScore.From(7.0)).ShouldBe(QualityTier.Good);
        bands.Classify(QualityScore.From(8.5)).ShouldBe(QualityTier.Excellent);
        Should.Throw<DomainException>(() => TierBands.Create(20, 20, 55, 70, 85));
    }

    [Fact]
    public void Provisional_score_uses_technical_and_metrics_only()
    {
        var result = ScoringPolicy.Default.Compute(QualityScore.From(6.0), QualityScore.From(5.0), null, ScoringWeights.StandardDefinition)!;

        // SD provisional weights 0.85 / 0.15: 0.85 × 6.0 + 0.15 × 5.0 = 5.85 → 5.9.
        result.IsProvisional.ShouldBeTrue();
        result.FinalScore.ShouldBe(QualityScore.From(5.9));
        result.IsCamSuspect.ShouldBeFalse();
        result.Breakdown.IsProvisional.ShouldBeTrue();
        result.Breakdown.AiWeight.ShouldBe(0);
        result.Breakdown.TechnicalWeight.ShouldBe(0.85);
        result.Breakdown.MetricsWeight.ShouldBe(0.15);
        result.Breakdown.BlendedScore.ShouldBe(5.85, 0.0001);
        result.Breakdown.PolicyVersion.ShouldBe(ScoringPolicy.Version);
    }

    [Fact]
    public void Breakdown_records_the_cap_that_lowered_a_cam_score()
    {
        var result = ScoringPolicy.Default.Compute(
            QualityScore.From(7.0), QualityScore.From(6.0), TestData.Verdict(4.0, SourceType.Cam, confidence: 0.9), ScoringWeights.StandardDefinition)!;

        result.FinalScore.ShouldBe(QualityScore.From(2.5));
        result.Breakdown.CapApplied.ShouldBe(2.5);
        result.Breakdown.BlendedScore.ShouldBe(4.8, 0.0001); // 0.7 × 4 + 0.2 × 7 + 0.1 × 6
        result.Breakdown.AiSourceType.ShouldBe(SourceType.Cam);
        result.Breakdown.AiConfidence.ShouldBe(0.9);
    }

    [Fact]
    public void Ai_verdict_dominates_the_sd_blend()
    {
        var result = ScoringPolicy.Default.Compute(
            QualityScore.From(6.0), QualityScore.From(5.0), TestData.Verdict(5.0, SourceType.DvdRip), ScoringWeights.StandardDefinition)!;

        result.IsProvisional.ShouldBeFalse();
        result.FinalScore.ShouldBe(QualityScore.From(5.2));
        result.Tier.ShouldBe(QualityTier.Poor);
    }

    [Fact]
    public void Confident_cam_verdict_is_capped_and_flagged_even_when_the_picture_is_sharp()
    {
        var result = ScoringPolicy.Default.Compute(
            QualityScore.From(8.0), QualityScore.From(9.0), TestData.Verdict(4.0, SourceType.Cam, confidence: 0.9), ScoringWeights.StandardDefinition)!;

        result.FinalScore.ShouldBe(QualityScore.FromTenths(25));
        result.IsCamSuspect.ShouldBeTrue();
    }

    [Fact]
    public void Low_confidence_cam_verdict_is_not_capped()
    {
        var result = ScoringPolicy.Default.Compute(
            QualityScore.From(8.0), QualityScore.From(9.0), TestData.Verdict(4.0, SourceType.Cam, confidence: 0.4), ScoringWeights.StandardDefinition)!;

        result.FinalScore.Tenths.ShouldBeGreaterThan(25);
        result.IsCamSuspect.ShouldBeFalse();
    }

    [Fact]
    public void Missing_components_are_renormalised()
    {
        var result = ScoringPolicy.Default.Compute(null, null, TestData.Verdict(7.0, SourceType.BluRay), ScoringWeights.HighDefinition)!;

        result.FinalScore.ShouldBe(QualityScore.From(7.0));
        ScoringPolicy.Default.Compute(null, null, null, ScoringWeights.HighDefinition).ShouldBeNull();
    }

    [Fact]
    public void Scoring_weights_must_sum_to_one()
    {
        Should.Throw<DomainException>(() => ScoringWeights.Create(0.5, 0.5, 0.5, 0.7, 0.3));
        ScoringWeights.Create(0.6, 0.3, 0.1, 0.8, 0.2).Ai.ShouldBe(0.6);
    }

    [Fact]
    public void Metrics_score_prefers_less_blocking()
    {
        var policy = MetricsScoringPolicy.Default;
        var clean = policy.Score([new FrameMetrics(90, 8, 240, 10, 4.0, 1.1)], ResolutionClass.Sd)!.Value;
        var blocky = policy.Score([new FrameMetrics(90, 8, 240, 10, 4.0, 2.6)], ResolutionClass.Sd)!.Value;
        var liftedFlat = policy.Score([new FrameMetrics(90, 40, 140, 10, 4.0, 1.1)], ResolutionClass.Sd)!.Value;

        clean.ShouldBeGreaterThan(blocky);
        clean.ShouldBeGreaterThan(liftedFlat);
        policy.Score([], ResolutionClass.Sd).ShouldBeNull();
    }

    private static TechnicalProfile HevcHd720(long videoBitrate) => new("matroska,webm", TimeSpan.FromHours(2), videoBitrate + 384_000,
        TestData.Video("hevc", 1280, 536, 23.976, 10, HdrFormat.Sdr, bitrate: videoBitrate), [new AudioStreamInfo("ac3", 6, "eng")], 0);
}
