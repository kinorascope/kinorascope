using Kinorascope.Domain.Analysis;
using Kinorascope.Domain.Catalog;
using Kinorascope.Infrastructure.Media.Capture;
using Shouldly;
using Xunit;

namespace Kinorascope.Infrastructure.Tests.Media;

/// <summary>
/// Broken keyframe index (found on a real AVI file): a fast seek decoded a P-frame without its
/// reference and the AI rated a grey residual picture. The capture falls back to a hybrid seek.
/// </summary>
public sealed class HybridSeekTests
{
    private static VideoStreamInfo Video() =>
        new("mpeg4", null, 640, 336, 25, 8, "yuv420p", null, null, HdrFormat.Sdr, null, null, null, "progressive", null);

    private static (string Seek, string Graph) Build(double seconds, FrameSeekMode mode)
    {
        var args = FfmpegCapturePlan.BuildArguments(@"D:\Movies DivX\s.avi", TimeSpan.FromSeconds(seconds), FrameKind.Sampled, Video(),
            TonemapMethod.None, @"I:\d\f1.jpg", null, @"I:\d\t\f1.jpg", 1280, 320, 1024, mode).ToList();
        return (args[args.IndexOf("-ss") + 1], args[args.IndexOf("-filter_complex") + 1]);
    }

    [Fact]
    public void Fast_seek_goes_straight_to_the_timestamp()
    {
        var (seek, graph) = Build(783.821, FrameSeekMode.Fast);

        seek.ShouldBe("783.821");
        graph.ShouldNotContain("trim");
    }

    [Fact]
    public void Hybrid_seek_starts_twenty_seconds_earlier_and_trims_before_the_metrics()
    {
        var (seek, graph) = Build(783.821, FrameSeekMode.Hybrid);

        seek.ShouldBe("763.821");
        graph.ShouldStartWith("[0:v]trim=start=20,setpts=PTS-STARTPTS,");
        graph.IndexOf("trim", StringComparison.Ordinal).ShouldBeLessThan(graph.IndexOf("signalstats", StringComparison.Ordinal));
    }

    [Fact]
    public void Extended_pre_roll_starts_sixty_seconds_earlier()
    {
        var args = FfmpegCapturePlan.BuildArguments(@"D:\Movies DivX\s.avi", TimeSpan.FromSeconds(783.821), FrameKind.Sampled, Video(),
            TonemapMethod.None, @"I:\d\f1.jpg", null, @"I:\d\t\f1.jpg", 1280, 320, 1024, FrameSeekMode.Hybrid, FfmpegCapturePlan.ExtendedHybridPreRoll).ToList();

        args[args.IndexOf("-ss") + 1].ShouldBe("723.821");
        args[args.IndexOf("-filter_complex") + 1].ShouldStartWith("[0:v]trim=start=60,");
    }

    [Fact]
    public void Hybrid_seek_near_the_start_decodes_from_zero()
    {
        var (seek, graph) = Build(7.5, FrameSeekMode.Hybrid);

        seek.ShouldBe("0");
        graph.ShouldStartWith("[0:v]trim=start=7.5,");
    }

    [Theory]
    [InlineData("[mpeg4 @ 000001cbe8bf4ec0] warning: first frame is no keyframe", true)]
    [InlineData("[h264 @ 0000] No keyframe found", true)]
    [InlineData("[image2 @ 0000] some unrelated message", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Missing_keyframe_warning_is_recognised(string? stderr, bool expected) =>
        FfmpegCapturePlan.ReportsMissingKeyframe(stderr).ShouldBe(expected);

    [Theory]
    [InlineData(128.005, 98, 181, 0.20, 13.89, true)]  // a film's frame #1 — grey residual
    [InlineData(128.045, 54, 171, 0.06, 6.98, true)]   // the same film's frame #3
    [InlineData(128.3, 35, 238, 0.0, 1.8, false)]      // a black-and-white film, not blocky
    [InlineData(80, 8, 240, 10, 9.5, false)]           // heavy blocking of a real picture (letterbox + subtitles)
    public void Decode_artefacts_are_told_apart_from_real_pictures(double average, double minimum, double maximum, double saturation, double block, bool expected) =>
        new FrameMetrics(average, minimum, maximum, saturation, 3.0, block).LooksLikeDecodeArtefact().ShouldBe(expected);
}
