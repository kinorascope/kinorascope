using Kinorascope.Domain.Transcoding;
using Shouldly;
using Xunit;

namespace Kinorascope.Domain.Tests.Transcoding;

/// <summary>An encode must show the original's pictures at the right places, and one that does not must not pass as finished.</summary>
public sealed class PictureCheckPolicyTests
{
    private const int Fps = 24;
    private static readonly DateTime Now = new(2026, 11, 18, 12, 0, 0, DateTimeKind.Utc);

    private static List<double> Film(int seconds, double psnr = 46) => Enumerable.Repeat(psnr, seconds * Fps).ToList();

    private static void Set(List<double> frames, int fromSecond, int toSecond, double psnr)
    {
        for (var frame = fromSecond * Fps; frame < toSecond * Fps; frame++)
        {
            frames[frame] = psnr;
        }
    }

    private static TranscodeEntry Running(string output = @"I:\Encodes\x [x265].mkv")
    {
        var entry = TranscodeEntry.Queue(null, "x", @"D:\x.mkv", 1, Now, string.Empty, TranscodeSettings.Default, output, [], 1, Now).Value;
        entry.Start("log", Now);
        return entry;
    }

    private static TranscodeResult Result(IReadOnlyList<string> warnings) =>
        new(1, TimeSpan.FromMinutes(1), 10, null, null, HdrMode.Sdr, X265Preset.Slow, "ffmpeg", [], warnings);

    [Fact]
    public void A_correct_encode_passes_even_at_a_modest_quality()
    {
        var frames = Film(600, 38);
        Set(frames, 100, 104, 31);

        var check = PictureCheckPolicy.Check(frames, Fps);

        check.Passed.ShouldBeTrue();
        check.TypicalPsnr.ShouldBe(38);
        check.LowestPsnr.ShouldBe(31);
    }

    [Fact]
    public void A_misplaced_part_is_found_with_its_place_in_the_film()
    {
        // A film whose part 3 (10:00–15:00) held pictures 3.55 s later than its place.
        var frames = Film(1200);
        Set(frames, 600, 900, 16);

        var check = PictureCheckPolicy.Check(frames, Fps);

        check.Passed.ShouldBeFalse();
        var found = check.Mismatches.ShouldHaveSingleItem();
        found.Start.ShouldBe(TimeSpan.FromMinutes(10));
        found.End.ShouldBe(TimeSpan.FromMinutes(15));
    }

    [Fact]
    public void Still_shots_inside_a_misplaced_part_do_not_split_it_but_a_far_one_is_a_stretch_of_its_own()
    {
        var frames = Film(1800);
        Set(frames, 300, 400, 16);
        Set(frames, 420, 500, 16); // 20 s that match by chance
        Set(frames, 1200, 1300, 16);

        var check = PictureCheckPolicy.Check(frames, Fps);

        check.Mismatches.Select(item => (item.Start.TotalSeconds, item.End.TotalSeconds)).ShouldBe([(300d, 500d), (1200d, 1300d)]);
    }

    [Fact]
    public void A_few_odd_frames_or_seconds_are_no_misplaced_part()
    {
        var frames = Film(300);
        Set(frames, 50, 50 + PictureCheckPolicy.MinimumWrongSeconds - 1, 12); // too few seconds
        for (var second = 100; second < 200; second++)
        {
            frames[second * Fps] = 10; // a flash in every second: the median frame is fine
        }

        PictureCheckPolicy.Check(frames, Fps).Passed.ShouldBeTrue();
    }

    [Fact]
    public void Nothing_to_compare_gives_no_stretch()
    {
        var check = PictureCheckPolicy.Check([], Fps);
        check.Passed.ShouldBeTrue();
        check.TypicalPsnr.ShouldBe(0);
    }

    [Fact]
    public void A_part_starts_on_its_frame_only_within_half_a_frame_of_its_place()
    {
        var timing = new VideoTiming(24000, 1001, true, 0, 0);
        double[] times = [.. Enumerable.Range(0, 200).Select(i => i * 1001 / 24000.0)];
        var part = PartPolicy.Place(PartPolicy.Split(times.Length, timing.FramesPerSecond, TimeSpan.FromSeconds(4)), times)[1];
        var expected = PartPolicy.ExpectedFirstPicture(part, times, timing);

        expected.ShouldBe(0.5 * 1001 / 24000, 1e-9);
        PartPolicy.ExpectedFirstPicture(part with { Seek = null }, null, timing).ShouldBe(0.5 * 1001 / 24000, 1e-9);
        PartPolicy.StartsOnItsFrame(expected + 0.001, expected, timing.FramesPerSecond).ShouldBeTrue();
        PartPolicy.StartsOnItsFrame(expected + (1001 / 24000.0), expected, timing.FramesPerSecond).ShouldBeFalse(); // one frame late
        PartPolicy.StartsOnItsFrame(expected + 3.55, expected, timing.FramesPerSecond).ShouldBeFalse();
    }

    [Fact]
    public void The_mark_goes_into_the_file_name_and_out_again()
    {
        const string Output = @"G:\Encodes\Sandmere Dynasty (1963)\Sandmere Dynasty (1963) part1 [x265].mkv";

        OutputNamingPolicy.NotVerifiedPath(Output).ShouldBe(@"G:\Encodes\Sandmere Dynasty (1963)\Sandmere Dynasty (1963) part1 [x265] [NOT VERIFIED].mkv");
        OutputNamingPolicy.NotVerifiedPath(Output, 2).ShouldBe(@"G:\Encodes\Sandmere Dynasty (1963)\Sandmere Dynasty (1963) part1 [x265] [NOT VERIFIED 2].mkv");
        OutputNamingPolicy.WithoutNotVerified(OutputNamingPolicy.NotVerifiedPath(Output)).ShouldBe(Output);
        OutputNamingPolicy.WithoutNotVerified(OutputNamingPolicy.NotVerifiedPath(Output, 2)).ShouldBe(Output);
        OutputNamingPolicy.WithoutNotVerified(Output).ShouldBe(Output);
    }

    [Fact]
    public void An_output_that_did_not_pass_is_not_a_usable_result_and_can_be_encoded_again()
    {
        const string Problem = "the pictures are not the original's at 0:10:00–0:15:00";
        var entry = Running();

        entry.Complete(Result([Problem]) with { NotVerified = [Problem] }, Now, @"I:\Encodes\x [x265] [NOT VERIFIED].mkv");

        entry.State.ShouldBe(TranscodeState.CompletedWithWarnings);
        entry.IsNotVerified.ShouldBeTrue();
        entry.CanEncodeAgain.ShouldBeTrue();
        entry.OutputPath.ShouldEndWith("[NOT VERIFIED].mkv");

        entry.Requeue(7, Now);

        entry.State.ShouldBe(TranscodeState.Queued);
        entry.Position.ShouldBe(7);
        entry.Result.ShouldBeNull();
        entry.OutputPath.ShouldBe(@"I:\Encodes\x [x265].mkv");
    }

    [Fact]
    public void An_ordinary_warning_leaves_the_output_usable_and_it_cannot_be_queued_again()
    {
        var entry = Running();

        entry.Complete(Result(["VMAF only 89.9 (lowest sample 88.5) — visible loss is likely"]), Now);

        entry.State.ShouldBe(TranscodeState.CompletedWithWarnings);
        entry.IsNotVerified.ShouldBeFalse();
        entry.CanEncodeAgain.ShouldBeFalse();
        entry.OutputPath.ShouldBe(@"I:\Encodes\x [x265].mkv");
        Should.Throw<Kinorascope.Domain.Common.DomainException>(() => entry.Requeue(2, Now));
    }
}
