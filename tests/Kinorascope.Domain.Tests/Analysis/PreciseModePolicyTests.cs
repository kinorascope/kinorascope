using Kinorascope.Domain.Analysis;
using Shouldly;
using Xunit;

namespace Kinorascope.Domain.Tests.Analysis;

public sealed class PreciseModePolicyTests
{
    [Theory]
    [InlineData(SourceType.Cam, 0.95, false, true)]
    [InlineData(SourceType.Telesync, 0.9, false, true)]
    [InlineData(SourceType.DvdRip, 0.40, false, true)]
    [InlineData(SourceType.DvdRip, 0.44, false, true)]
    [InlineData(SourceType.DvdRip, 0.45, false, false)]
    [InlineData(SourceType.DvdRip, 0.55, false, false)]
    [InlineData(SourceType.Screener, 0.8, false, false)]
    [InlineData(SourceType.Cam, 0.3, true, false)]
    public void Escalates_cam_grade_and_uncertain_verdicts_once(SourceType sourceType, double confidence, bool isSecondOpinion, bool expected) =>
        PreciseModePolicy.ShouldEscalate(sourceType, confidence, isSecondOpinion).ShouldBe(expected);
}
