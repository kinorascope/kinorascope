using Kinorascope.Domain.Analysis;
using Kinorascope.Domain.Catalog;
using Kinorascope.Infrastructure.Media.Capture;
using Shouldly;
using Xunit;

namespace Kinorascope.Infrastructure.Tests.Media;

public sealed class FfmpegCapturePlanTests
{
    private static VideoStreamInfo Video(int width, int height, HdrFormat hdr = HdrFormat.Sdr, string? dar = null, int? dvProfile = null, int? dvCompatibility = null) =>
        new("hevc", null, width, height, 24, 10, "yuv420p10le", null, null, hdr, dvProfile, dvCompatibility, dar, "progressive", null);

    [Fact]
    public void Sdr_frame_has_no_tonemapping_and_no_ai_copy_when_small()
    {
        var args = FfmpegCapturePlan.BuildArguments(@"D:\Movies DivX\a.avi", TimeSpan.FromSeconds(1800.5), FrameKind.Sampled,
            Video(720, 288), TonemapMethod.None, @"I:\d\f1.jpg", null, @"I:\d\t\f1.jpg", 1280, 320, 1024);

        var graph = args[args.ToList().IndexOf("-filter_complex") + 1];
        graph.ShouldNotContain("zscale");
        graph.ShouldContain("split=2");
        graph.ShouldContain("metadata=mode=print:file=metrics.txt");
        graph.ShouldNotContain(":\\", Case.Insensitive);
        args.ShouldContain("-an");
        args.ShouldContain("1800.5");
        args.ToList().IndexOf("-ss").ShouldBeLessThan(args.ToList().IndexOf("-i"), "fast seek needs -ss before -i");
    }

    [Fact]
    public void Hdr10_uhd_frame_is_tonemapped_and_gets_an_ai_copy()
    {
        var video = Video(3840, 1600, HdrFormat.Hdr10);
        FfmpegCapturePlan.ChooseTonemap(video).ShouldBe(TonemapMethod.ZscaleHable);

        var args = FfmpegCapturePlan.BuildArguments(@"D:\Movies HD\i.mkv", TimeSpan.FromSeconds(2400), FrameKind.Sampled,
            video, TonemapMethod.ZscaleHable, @"I:\d\f1.jpg", @"I:\d\ai\f1.jpg", @"I:\d\t\f1.jpg", 1280, 320, 1024);

        var graph = args[args.ToList().IndexOf("-filter_complex") + 1];
        graph.ShouldStartWith("[0:v]zscale=t=linear");
        graph.ShouldContain("split=3");
        graph.ShouldContain("[ai_in]scale=1280:-2[ai]");
        args.ShouldContain(@"I:\d\ai\f1.jpg");
    }

    [Fact]
    public void Dolby_vision_profile_5_uses_libplacebo_but_profile_7_uses_zscale()
    {
        FfmpegCapturePlan.ChooseTonemap(Video(3840, 2160, HdrFormat.DolbyVision, dvProfile: 5, dvCompatibility: 0)).ShouldBe(TonemapMethod.Libplacebo);
        FfmpegCapturePlan.ChooseTonemap(Video(3840, 2160, HdrFormat.DolbyVision, dvProfile: 7, dvCompatibility: 6)).ShouldBe(TonemapMethod.ZscaleHable);
    }

    [Fact]
    public void Anamorphic_dvd_is_widened_to_its_display_aspect_ratio()
    {
        var video = Video(720, 576, dar: "16:9");

        FfmpegCapturePlan.DisplayWidth(video).ShouldBe(1024);
        var args = FfmpegCapturePlan.BuildArguments("s", TimeSpan.Zero, FrameKind.Sampled, video, TonemapMethod.None, "i", null, "t", 1280, 320, 1024);
        args[args.ToList().IndexOf("-filter_complex") + 1].ShouldContain("scale=1024:576,setsar=1");
        FfmpegCapturePlan.DisplayWidth(Video(720, 288, dar: "5:2")).ShouldBe(720);
    }

    [Fact]
    public void Native_crop_is_centred_and_limited_to_the_picture()
    {
        var args = FfmpegCapturePlan.BuildArguments("s", TimeSpan.Zero, FrameKind.NativeCrop, Video(3840, 1600), TonemapMethod.None, "i", null, "t", 1280, 320, 1024);

        args[args.ToList().IndexOf("-filter_complex") + 1].ShouldContain("crop=1024:1024:1408:288");
    }

    [Fact]
    public void A_native_crop_can_be_placed_and_stays_inside_the_picture()
    {
        string Crop(CropOffset at)
        {
            var args = FfmpegCapturePlan.BuildArguments("s", TimeSpan.Zero, FrameKind.NativeCrop, Video(3840, 1600), TonemapMethod.None, "i", null, "t", 1280, 320, 1024,
                cropAt: at);
            return args[args.ToList().IndexOf("-filter_complex") + 1];
        }

        Crop(new CropOffset(2560, 100)).ShouldContain("crop=1024:1024:2560:100");
        Crop(new CropOffset(5000, 900)).ShouldContain("crop=1024:1024:2816:576", Case.Sensitive, "clamped to the picture");
    }

    [Fact]
    public void The_detail_map_is_measured_into_a_pgm_and_read_back()
    {
        FfmpegCapturePlan.DetailMapSize(3840, 1608).ShouldBe((120, 50));
        FfmpegCapturePlan.DetailMapSize(20, 20).ShouldBe((1, 1));
        var args = FfmpegCapturePlan.BuildDetailMapArguments(@"I:\data\frames\f1.jpg", 120, 50);
        args[args.ToList().IndexOf("-vf") + 1].ShouldBe("format=gray,scale=iw/2:ih/2:flags=area,sobel,scale=120:50:flags=area,format=gray");
        args[^1].ShouldBe(FfmpegCapturePlan.DetailMapFileName, "relative to the working folder");
        args[args.ToList().IndexOf("-vf") + 1].ShouldNotContain(":\\", Case.Sensitive, "no drive path inside a filter");

        byte[] pgm = [.. Pgm('5', "# made by a test\n3 2\n255\n"), 0, 10, 20, 30, 40, 250];
        var map = FfmpegCapturePlan.ParsePgm(pgm)!;
        (map.Columns, map.Rows).ShouldBe((3, 2));
        map[2, 1].ShouldBe((byte)250);
        FfmpegCapturePlan.ParsePgm([.. Pgm('5', "3 2\n255\n"), 1, 2]).ShouldBeNull("too short");
        FfmpegCapturePlan.ParsePgm([.. Pgm('6', "1 1\n255\n"), 0, 0, 0]).ShouldBeNull("a colour picture");
    }

    [Fact]
    public void Metrics_parser_reads_the_first_frame_block()
    {
        const string text = """
            frame:0    pts:45000  pts_time:1800
            lavfi.signalstats.YMIN=8
            lavfi.signalstats.YAVG=97.9773
            lavfi.signalstats.YMAX=242
            lavfi.signalstats.SATAVG=8.00424
            lavfi.blur=5.214901
            lavfi.block=1.615026
            frame:1    pts:45001  pts_time:1800.04
            lavfi.signalstats.YAVG=10
            """;

        var metrics = FfmpegMetricsParser.Parse(text)!;

        metrics.LumaAverage.ShouldBe(97.9773, 0.0001);
        metrics.LumaMinimum.ShouldBe(8);
        metrics.Blur.ShouldBe(5.214901, 0.000001);
        metrics.Blockiness.ShouldBe(1.615026, 0.000001);
        FfmpegMetricsParser.Parse("nothing").ShouldBeNull();
    }

    [Fact]
    public void Metrics_parser_ignores_non_finite_values()
    {
        const string text = """
            frame:0    pts:45000  pts_time:1800
            lavfi.signalstats.YMIN=16
            lavfi.signalstats.YAVG=16
            lavfi.signalstats.YMAX=16
            lavfi.blur=nan
            lavfi.block=-nan
            """;

        var metrics = FfmpegMetricsParser.Parse(text)!;

        metrics.Blur.ShouldBe(0);
        metrics.Blockiness.ShouldBe(0);
        double.IsFinite(metrics.LumaAverage).ShouldBeTrue();
    }

    /// <summary>A PGM header: <c>P</c>, the kind (5 = binary grey, 6 = binary colour), then the rest.</summary>
    private static byte[] Pgm(char kind, string rest) => System.Text.Encoding.ASCII.GetBytes($"P{kind}\n{rest}");
}
