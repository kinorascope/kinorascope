using Kinorascope.Domain.Analysis;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Common;
using Kinorascope.Domain.Usage;
using Shouldly;
using Xunit;

namespace Kinorascope.Domain.Tests.Analysis;

/// <summary>Analysis records: metrics evaluation, AI priority, call traces and the provisional weight change.</summary>
public sealed class AnalysisRecordsTests
{
    private static FrameMetrics Frame(double lumaMin, double lumaMax, double blur, double block, double saturation = 9) =>
        new(80, lumaMin, lumaMax, saturation, blur, block);

    [Fact]
    public void Sd_provisional_weights_follow_user_decision_p13()
    {
        ScoringWeights.StandardDefinition.ProvisionalTechnical.ShouldBe(0.85);
        ScoringWeights.StandardDefinition.ProvisionalMetrics.ShouldBe(0.15);
        ScoringWeights.StandardDefinition.Ai.ShouldBe(0.70);
        ScoringWeights.HighDefinition.ProvisionalTechnical.ShouldBe(0.85);
    }

    [Fact]
    public void Metrics_evaluation_records_aggregates_partial_scores_and_penalties()
    {
        var frames = new[] { Frame(40, 150, 5.0, 2.1), Frame(36, 140, 6.0, 2.1) };

        var evaluation = MetricsScoringPolicy.Default.Evaluate(frames, ResolutionClass.Sd).ShouldNotBeNull();

        evaluation.FrameCount.ShouldBe(2);
        evaluation.BlockinessMean.ShouldBe(2.1, 0.0001);
        evaluation.BlurMean.ShouldBe(5.5, 0.0001);
        evaluation.LumaMinimumMean.ShouldBe(38);
        evaluation.LumaMinimumLowest.ShouldBe(36);
        evaluation.DynamicRangeMean.ShouldBe(107);
        evaluation.LiftedBlacksPenalty.ShouldBe(1);
        evaluation.FlatRangePenalty.ShouldBe(1);
        evaluation.BlockScore.ShouldBe(6.0, 0.0001);   // halfway between 1.2 (10) and 3.0 (2)
        evaluation.BlurScore.ShouldBe(6.5, 0.0001);    // halfway between 3.0 (10) and 8.0 (3)
        evaluation.Score.ShouldBe((0.65 * 6.0) + (0.35 * 6.5) - 2, 0.0001);
        evaluation.PolicyVersion.ShouldBe(MetricsScoringPolicy.Version);
        MetricsScoringPolicy.Default.Score(frames, ResolutionClass.Sd).ShouldBe(evaluation.ToQualityScore());
        MetricsScoringPolicy.Default.Evaluate([], ResolutionClass.Sd).ShouldBeNull();
    }

    [Fact]
    public void Suspicious_items_are_queued_before_merely_low_technical_ones()
    {
        var camLike = AiPriorityPolicy.Rank(QualityScore.From(4.5), TestData.Metrics(3.0, lowestLuma: 40, range: 100));
        var lowTechnical = AiPriorityPolicy.Rank(QualityScore.From(2.0), TestData.Metrics(6.5));
        var ordinary = AiPriorityPolicy.Rank(QualityScore.From(5.5), TestData.Metrics(6.5));
        var notCaptured = AiPriorityPolicy.Rank(QualityScore.From(5.0), (MetricsEvaluation?)null);

        camLike.Signals.ShouldBe(SuspicionSignals.LiftedBlacksEverywhere | SuspicionSignals.FlatDynamicRange | SuspicionSignals.LowMetricsScore);
        camLike.Suspicion.ShouldBe(4 + 2 + 1 + 0.5);
        lowTechnical.Signals.ShouldBe(SuspicionSignals.LowTechnicalScore);
        ordinary.Signals.ShouldBe(SuspicionSignals.None);
        notCaptured.Suspicion.ShouldBe(0);

        var order = AiPriorityPolicy.Order(new[] { ("ordinary", ordinary), ("low", lowTechnical), ("cam", camLike) }, x => x.Item2)
            .Select(x => x.Item1)
            .ToList();
        order.ShouldBe(["cam", "low", "ordinary"]);
    }

    [Fact]
    public void Primitive_rank_matches_the_evaluation_rank()
    {
        var metrics = TestData.Metrics(3.5, lowestLuma: 33, range: 130);

        AiPriorityPolicy.Rank(QualityScore.From(4.0), metrics)
            .ShouldBe(AiPriorityPolicy.Rank(QualityScore.From(4.0), metrics.ToQualityScore(), metrics.LumaMinimumLowest, metrics.DynamicRangeMean));
    }

    [Fact]
    public void Call_trace_truncates_long_texts_and_rides_on_the_usage_record()
    {
        var longAnswer = new string('x', AiCallTrace.MaximumTextLength + 50);
        var trace = AiCallTrace.Create("sonnet", "low", "Base64StreamJson", true, Guid.NewGuid(), "Movie: Hazelmere Rise (1979)",
            [new AiImageTrace(FrameKind.Sampled, 1, 754, 720, 288, 27_062)], longAnswer);

        trace.Response!.Length.ShouldBe(AiCallTrace.MaximumTextLength + 1);
        trace.Images.ShouldHaveSingleItem().Bytes.ShouldBe(27_062);

        var record = AiUsageRecord.Create(TestData.Now, AiCallPurpose.Assessment, "claude-sonnet-5-5", "v1", MediaItemId.New(), TokenUsage.None,
            1_000_000, 0.0136, 2700, 2, true, null, null, null, trace);
        record.Trace.ShouldBe(trace);
    }

    [Fact]
    public void Quality_summary_carries_the_queue_signals_of_the_analysis()
    {
        var analysis = QualityAnalysis.Start(MediaItemId.New(), 0, QualityScore.From(5.0), TestData.Now);
        analysis.AddFrame(TestData.Frame(1, MediaFileId.New()));
        analysis.MarkFramesCaptured(TestData.Metrics(4.0, lowestLuma: 35, range: 110), TestData.Now);
        analysis.Score(ScoringPolicy.Default, ScoringWeights.StandardDefinition, TestData.Now);

        var summary = QualitySummary.From(analysis);

        summary.LumaMinimumLowest.ShouldBe(35);
        summary.DynamicRangeMean.ShouldBe(110);
        summary.MetricsScore.ShouldBe(QualityScore.From(4.0));
    }

    [Fact]
    public void Reevaluating_metrics_requires_captured_frames()
    {
        var analysis = QualityAnalysis.Start(MediaItemId.New(), 0, QualityScore.From(5.0), TestData.Now);
        Should.Throw<DomainException>(() => analysis.ReevaluateMetrics(TestData.Metrics(5.0)));

        analysis.AddFrame(TestData.Frame(1, MediaFileId.New()));
        analysis.MarkFramesCaptured(TestData.Metrics(5.0), TestData.Now);
        analysis.ReevaluateMetrics(TestData.Metrics(3.0));

        analysis.MetricsScore.ShouldBe(QualityScore.From(3.0));
    }
}
