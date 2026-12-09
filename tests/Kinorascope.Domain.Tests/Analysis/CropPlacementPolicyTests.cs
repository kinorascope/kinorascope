using Kinorascope.Domain.Analysis;
using Kinorascope.Domain.Common;
using Shouldly;
using Xunit;

namespace Kinorascope.Domain.Tests.Analysis;

/// <summary>Which frames get a native crop and where in the frame it lies.</summary>
public sealed class CropPlacementPolicyTests
{
    private static readonly MediaFileId File = MediaFileId.New();

    private static DetailMap Map(int columns, int rows, Func<int, int, byte> value) =>
        new(columns, rows, [.. Enumerable.Range(0, columns * rows).Select(i => value(i % columns, i / columns))]);

    [Fact]
    public void A_crop_lies_where_the_frame_shows_the_most_detail()
    {
        // A 3840 × 1608 frame in cells of 32 px (120 × 50): a flat field with a detailed block at the lower right.
        var map = Map(120, 50, (column, row) => column >= 80 && row >= 20 ? (byte)200 : (byte)5);

        var at = CropPlacementPolicy.Place(map, 3840, 1608, 1024, 1024);

        at.X.ShouldBeGreaterThanOrEqualTo(80 * 32 - 2);
        at.X.ShouldBeLessThanOrEqualTo(3840 - 1024);
        at.Y.ShouldBeInRange(1608 - 1024 - 8, 1608 - 1024, "as low as the cells let it");
        (at.X % 2, at.Y % 2).ShouldBe((0, 0), "even offsets for 4:2:0 pictures");
    }

    [Fact]
    public void Without_a_usable_map_or_with_a_flat_frame_the_crop_lies_in_the_middle()
    {
        var middle = new CropOffset((3840 - 1024) / 2, (1608 - 1024) / 2);
        CropPlacementPolicy.Place(null, 3840, 1608, 1024, 1024).ShouldBe(middle);
        CropPlacementPolicy.Place(Map(120, 50, (_, _) => 0), 3840, 1608, 1024, 1024).ShouldBe(middle);
        CropPlacementPolicy.Place(new DetailMap(120, 50, [1, 2, 3]), 3840, 1608, 1024, 1024).ShouldBe(middle, "a map shorter than it says");
        CropPlacementPolicy.Place(Map(30, 12, (c, _) => (byte)c), 960, 400, 1024, 1024).ShouldBe(new CropOffset(0, 0), "a crop as big as the frame");
    }

    [Fact]
    public void The_missing_crops_come_from_the_sharpest_frames_without_a_crop()
    {
        var frames = new[] { Frame(1, blur: 4.4), Frame(2, blur: 3.3), Frame(3, blur: 6.1), Frame(4, blur: 3.9), Frame(5, blur: 3.6) };
        var crop = FrameSample.Create(FrameKind.NativeCrop, 1, File, 1, frames[1].Timestamp, "c1.jpg", null, "t.jpg", 1024, 1024,
            new FrameMetrics(80, 8, 240, 10, 3.3, 1.1), TonemapMethod.None, TestData.Now);

        CropPlacementPolicy.FramesForMissingCrops(frames, [], 3).Select(f => f.Index).ShouldBe([2, 5, 4]);
        CropPlacementPolicy.FramesForMissingCrops(frames, [crop], 3).Select(f => f.Index).ShouldBe([5, 4], "frame 2 has its crop");
        CropPlacementPolicy.FramesForMissingCrops(frames, [crop], 1).ShouldBeEmpty();
        CropPlacementPolicy.FramesForMissingCrops(frames[..2], [], 5).Count.ShouldBe(2, "no more crops than frames");
    }

    private static FrameSample Frame(int index, double blur) =>
        FrameSample.Create(FrameKind.Sampled, index, File, 1, TimeSpan.FromMinutes(index * 10), $"f{index}.jpg", null, $"t{index}.jpg", 3840, 1608,
            new FrameMetrics(80, 8, 240, 10, blur, 1.2), TonemapMethod.None, TestData.Now);
}
