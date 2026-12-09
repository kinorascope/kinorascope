using Kinorascope.Domain.Analysis;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Common;
using Shouldly;
using Xunit;

namespace Kinorascope.Domain.Tests.Analysis;

public sealed class AnalysisTests
{
    private static readonly MediaFileId FileA = MediaFileId.New();
    private static readonly MediaFileId FileB = MediaFileId.New();

    [Fact]
    public void Frame_placement_is_reproducible_and_stratified()
    {
        var parts = new[] { new PartDuration(FileA, 1, TimeSpan.FromMinutes(100)) };
        var seed = FramePlacementPolicy.SeedFor(MediaItemId.New(), 0);

        var first = FramePlacementPolicy.Default.Place(parts, 5, seed);
        var second = FramePlacementPolicy.Default.Place(parts, 5, seed);

        first.ShouldBe(second);
        first.Count.ShouldBe(5);
        first.Select(p => p.Timestamp).ShouldBeInOrder(SortDirection.Ascending);
        first.ShouldAllBe(p => p.Timestamp >= TimeSpan.FromMinutes(8) && p.Timestamp <= TimeSpan.FromMinutes(92));
        for (var i = 0; i < 5; i++)
        {
            var segmentStart = 8 + (i * 16.8);
            first[i].Timestamp.TotalMinutes.ShouldBeInRange(segmentStart, segmentStart + 16.8);
        }
    }

    [Fact]
    public void Re_rolling_changes_positions()
    {
        var itemId = MediaItemId.New();
        var parts = new[] { new PartDuration(FileA, 1, TimeSpan.FromMinutes(100)) };

        var roll0 = FramePlacementPolicy.Default.Place(parts, 5, FramePlacementPolicy.SeedFor(itemId, 0));
        var roll1 = FramePlacementPolicy.Default.Place(parts, 5, FramePlacementPolicy.SeedFor(itemId, 1));

        roll0.ShouldNotBe(roll1);
    }

    [Fact]
    public void Multi_part_items_use_the_concatenated_timeline()
    {
        var parts = new[]
        {
            new PartDuration(FileA, 1, TimeSpan.FromMinutes(50)),
            new PartDuration(FileB, 2, TimeSpan.FromMinutes(50)),
        };

        var placements = FramePlacementPolicy.Default.Place(parts, 5, 42);

        placements.Count(p => p.FileId == FileA).ShouldBeGreaterThanOrEqualTo(2);
        placements.Count(p => p.FileId == FileB).ShouldBeGreaterThanOrEqualTo(2);
        placements.ShouldAllBe(p => p.Timestamp < TimeSpan.FromMinutes(50));
    }

    [Fact]
    public void Retry_timestamp_stays_inside_the_part()
    {
        var placement = new FramePlacement(1, FileA, 1, TimeSpan.FromSeconds(95));

        FramePlacementPolicy.Default.RetryTimestamp(placement, 1, TimeSpan.FromSeconds(200)).ShouldBe(TimeSpan.FromSeconds(102));
        FramePlacementPolicy.Default.RetryTimestamp(placement, 2, TimeSpan.FromSeconds(100)).ShouldBeLessThan(TimeSpan.FromSeconds(100));
    }

    [Fact]
    public void Analysis_lifecycle_from_frames_to_score()
    {
        var analysis = QualityAnalysis.Start(MediaItemId.New(), 0, QualityScore.From(6.0), TestData.Now);
        analysis.AddFrame(TestData.Frame(1, FileA));
        analysis.AddFrame(TestData.Frame(2, FileA));
        Should.Throw<DomainException>(() => analysis.RecordAiVerdict(TestData.Verdict(5, SourceType.DvdRip), TestData.Now));

        analysis.MarkFramesCaptured(TestData.Metrics(5.0), TestData.Now);
        var provisional = analysis.Score(ScoringPolicy.Default, ScoringWeights.StandardDefinition, TestData.Now)!;
        provisional.IsProvisional.ShouldBeTrue();
        analysis.Status.ShouldBe(AnalysisStatus.Completed);

        analysis.RecordAiVerdict(TestData.Verdict(5.0, SourceType.DvdRip), TestData.Now);
        var assessed = analysis.Score(ScoringPolicy.Default, ScoringWeights.StandardDefinition, TestData.Now)!;
        assessed.IsProvisional.ShouldBeFalse();
        analysis.FinalScore.ShouldBe(assessed.FinalScore);
        analysis.MetricsEvaluation!.PolicyVersion.ShouldBe(MetricsScoringPolicy.Version);
        analysis.ScoreBreakdown!.IsProvisional.ShouldBeFalse();
        analysis.ScoreBreakdown.AiWeight.ShouldBe(0.70);
        analysis.ScoreBreakdown.FinalScore.ShouldBe(assessed.FinalScore.Value);
    }

    [Fact]
    public void Stronger_model_verdict_wins_over_newer_weaker_one()
    {
        var analysis = QualityAnalysis.Start(MediaItemId.New(), 0, null, TestData.Now);
        analysis.AddFrame(TestData.Frame(1, FileA));
        analysis.MarkFramesCaptured(null, TestData.Now);

        analysis.RecordAiVerdict(TestData.Verdict(2.0, SourceType.Cam, model: "claude-opus-5-5", at: TestData.Now), TestData.Now);
        analysis.RecordAiVerdict(TestData.Verdict(6.0, SourceType.DvdRip, model: "claude-sonnet-5-5", at: TestData.Now.AddMinutes(5)), TestData.Now);

        analysis.EffectiveVerdict!.SourceType.ShouldBe(SourceType.Cam);
    }

    [Fact]
    public void The_verdict_in_the_middle_of_the_strongest_models_verdicts_with_its_newest_question_counts()
    {
        var analysis = QualityAnalysis.Start(MediaItemId.New(), 0, null, TestData.Now);
        analysis.AddFrame(TestData.Frame(1, FileA));
        analysis.MarkFramesCaptured(null, TestData.Now);
        const string Opus = "claude-opus-5-5";

        // The same model, the same frames, the same question, six times in a row (a 2160p film, 2026-12-09).
        double[] answers = [7.5, 8.4, 8.5, 8.6, 8.5, 8.5];
        for (var i = 0; i < answers.Length; i++)
        {
            analysis.RecordAiVerdict(TestData.Verdict(answers[i], SourceType.BluRay, model: Opus, at: TestData.Now.AddMinutes(i), prompt: "v3"), TestData.Now);
            if (i == 0)
            {
                analysis.EffectiveVerdict!.Score.Value.ShouldBe(7.5, "one verdict counts alone");
            }
        }

        analysis.EffectiveVerdictGroup.Count.ShouldBe(6);
        analysis.EffectiveVerdict!.Score.Value.ShouldBe(8.5, "the middle, not the newest or a stray 7.5");
        analysis.EffectiveAiScore!.Value.Value.ShouldBe(8.5);
        analysis.EffectiveVerdict.AssessedAtUtc.ShouldBe(TestData.Now.AddMinutes(4), "of the two in the middle (8.5, 8.5) the newer");

        // An older question and a weaker model do not join the group; a newer question of the strongest model starts a new one.
        analysis.RecordAiVerdict(TestData.Verdict(9.9, SourceType.Remux, model: Opus, at: TestData.Now.AddMinutes(-10), prompt: "v2"), TestData.Now);
        analysis.RecordAiVerdict(TestData.Verdict(3.0, SourceType.Cam, model: "claude-sonnet-5-5", at: TestData.Now.AddMinutes(30), prompt: "v3"), TestData.Now);
        analysis.EffectiveVerdict!.Score.Value.ShouldBe(8.5);
        analysis.EffectiveVerdictGroup.Count.ShouldBe(6);
        analysis.RecordAiVerdict(TestData.Verdict(9.1, SourceType.BluRay, model: Opus, at: TestData.Now.AddMinutes(40), prompt: "v4"), TestData.Now);
        analysis.EffectiveVerdict!.Score.Value.ShouldBe(9.1);
        analysis.EffectiveVerdictGroup.ShouldHaveSingleItem();

        // Two verdicts: the newer of the two counts, as before.
        var two = QualityAnalysis.Start(MediaItemId.New(), 0, null, TestData.Now);
        two.AddFrame(TestData.Frame(1, FileA));
        two.MarkFramesCaptured(null, TestData.Now);
        two.RecordAiVerdict(TestData.Verdict(8.3, SourceType.BluRay, at: TestData.Now), TestData.Now);
        two.RecordAiVerdict(TestData.Verdict(8.8, SourceType.WebDl, at: TestData.Now.AddMinutes(1)), TestData.Now);
        two.EffectiveVerdict!.SourceType.ShouldBe(SourceType.WebDl, "the newer of the two in the middle gives the source");
        two.EffectiveAiScore!.Value.Value.ShouldBe(8.6, "the mean of the two in the middle (8.55, halves up) — the second answer does not replace the first");
        two.Score(ScoringPolicy.Default, ScoringWeights.HighDefinition, TestData.Now)!.Breakdown.AiScore.ShouldBe(8.6);
        QualitySummary.From(two).AiScore!.Value.Value.ShouldBe(8.6);
        two.FinalScore.ShouldBe(QualityScore.FromTenths(86), "only the AI score here: no technical or metrics score");
        QualityAnalysis.Start(MediaItemId.New(), 0, null, TestData.Now).EffectiveVerdictGroup.ShouldBeEmpty();
    }

    [Fact]
    public void A_native_crop_can_be_added_after_the_capture_but_not_to_a_replaced_analysis()
    {
        var analysis = QualityAnalysis.Start(MediaItemId.New(), 0, null, TestData.Now);
        analysis.AddFrame(TestData.Frame(1, FileA));
        analysis.MarkFramesCaptured(null, TestData.Now);
        analysis.Score(ScoringPolicy.Default, ScoringWeights.HighDefinition, TestData.Now);
        var crop = FrameSample.Create(FrameKind.NativeCrop, 2, FileA, 1, TimeSpan.FromMinutes(10), @"frames\crop2.jpg", null, @"frames\thumbs\crop2.jpg",
            1024, 1024, new FrameMetrics(90, 8, 240, 10, 4, 1.2), TonemapMethod.None, TestData.Now);

        analysis.AddNativeCrop(crop, TestData.Now);
        analysis.NativeCrops.ShouldHaveSingleItem().Index.ShouldBe(2);
        analysis.SampledFrames.ShouldHaveSingleItem("the sampled frames stay as they are");
        Should.Throw<DomainException>(() => analysis.AddNativeCrop(crop, TestData.Now), "the same crop twice");
        Should.Throw<DomainException>(() => analysis.AddNativeCrop(TestData.Frame(2, FileA), TestData.Now), "only a crop");
        analysis.Supersede(TestData.Now);
        Should.Throw<DomainException>(() => analysis.AddNativeCrop(crop, TestData.Now));
    }

    [Fact]
    public void Duplicate_frames_and_empty_capture_are_rejected()
    {
        var analysis = QualityAnalysis.Start(MediaItemId.New(), 0, null, TestData.Now);
        Should.Throw<DomainException>(() => analysis.MarkFramesCaptured(null, TestData.Now));

        analysis.AddFrame(TestData.Frame(1, FileA));
        Should.Throw<DomainException>(() => analysis.AddFrame(TestData.Frame(1, FileA)));
    }

    [Theory]
    [InlineData("claude-opus-5-5", 3)]
    [InlineData("opus", 3)]
    [InlineData("claude-sonnet-5-5", 2)]
    [InlineData("claude-haiku-4-5-20251001", 1)]
    [InlineData("something-else", 0)]
    public void Model_ranks(string model, int rank) => AiVerdict.RankModel(model).ShouldBe(rank);
}
