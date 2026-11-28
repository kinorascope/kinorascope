using Kinorascope.Domain.Analysis;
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
