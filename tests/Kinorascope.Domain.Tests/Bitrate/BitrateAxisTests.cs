using Kinorascope.Domain.Bitrate;
using Shouldly;
using Xunit;

namespace Kinorascope.Domain.Tests.Bitrate;

/// <summary>The bitrate axis follows what is drawn: the lines, the file's average and this file's band without its rarest peaks.</summary>
public sealed class BitrateAxisTests
{
    [Fact]
    public void One_rare_peak_of_the_band_no_longer_squeezes_the_lines_to_the_bottom()
    {
        // 200 buckets of 30 s: the lines stay under 9.5 Mbps, the band's highest seconds under 7 — and one second of 16 Mbps.
        var lines = Enumerable.Range(0, 200).Select(i => 2_000 + (i % 10 * 750.0)).ToList();
        var highs = Enumerable.Range(0, 200).Select(i => i == 120 ? 16_000.0 : 3_000 + (i % 8 * 500.0)).ToList();

        var reach = BitrateSeriesPolicy.AxisReach(lines, highs, 2_210);

        reach.ShouldBe(lines.Max() * BitrateSeriesPolicy.AxisRoom, 1e-6);
        reach.ShouldBeLessThan(11_000);
    }

    [Fact]
    public void The_other_files_band_that_is_not_drawn_does_not_count()
    {
        // The earlier file's highest seconds (35 Mbps) are not passed: only the lines and this file's band are drawn.
        var lines = new[] { 9_000.0, 4_000, 1_200, 2_500 };
        var thisBand = new[] { 3_000.0, 12_000, 2_000, 2_500 };

        BitrateSeriesPolicy.AxisReach(lines, thisBand, 1_200).ShouldBe(12_000 * BitrateSeriesPolicy.AxisRoom, 1e-6, "few seconds in view: the highest counts");
    }

    [Fact]
    public void A_short_range_keeps_every_peak_and_the_average_always_fits()
    {
        var highs = Enumerable.Range(0, 49).Select(i => i == 7 ? 20_000.0 : 4_000).ToList();

        BitrateSeriesPolicy.AxisReach([3_000], highs, 2_000).ShouldBe(20_000 * BitrateSeriesPolicy.AxisRoom, 1e-6);
        BitrateSeriesPolicy.AxisReach([500], [], 2_000).ShouldBe(2_000 * BitrateSeriesPolicy.AxisRoom, 1e-6);
        BitrateSeriesPolicy.AxisReach([], [], double.NaN).ShouldBe(0);
        BitrateSeriesPolicy.AxisReach([double.PositiveInfinity, 800], [double.NaN], 0).ShouldBe(800 * BitrateSeriesPolicy.AxisRoom, 1e-6);
    }
}
