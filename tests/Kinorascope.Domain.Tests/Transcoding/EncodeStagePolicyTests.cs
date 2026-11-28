using Kinorascope.Domain.Transcoding;
using Shouldly;
using Xunit;

namespace Kinorascope.Domain.Tests.Transcoding;

/// <summary>The stages of an encode: parts on the real frame times and the checks between the stages.</summary>
public sealed class EncodeStagePolicyTests
{
    private const double Frame = 1001 / 24000.0;

    /// <summary>Frame times of a 23.976 fps film that lacks the given frame slots (a film measured without slots 2 and 3).</summary>
    private static List<double> Times(int frames, params int[] missingSlots)
    {
        var times = new List<double>(frames);
        for (var slot = 0; times.Count < frames; slot++)
        {
            if (!missingSlots.Contains(slot))
            {
                times.Add(Math.Round(slot * Frame, 3)); // Matroska milliseconds
            }
        }

        return times;
    }

    [Fact]
    public void Parts_start_half_way_between_the_real_frames_and_end_where_the_next_part_starts()
    {
        // A film without two source frames: 125 ms after the second frame — every later frame two slots late.
        var times = Times(7193 * 3 + 100, 2, 3);
        var parts = PartPolicy.Place(PartPolicy.Split(times.Count, 24000 / 1001.0), times);

        parts.Count.ShouldBe(3);
        parts[0].Seek.ShouldBeNull();
        parts[1].Seek.ShouldNotBeNull().ShouldBe((times[7192] + times[7193]) / 2, 1e-9);
        parts[1].Seek!.Value.ShouldBeGreaterThan(times[7192]);
        parts[1].Seek!.Value.ShouldBeLessThan(times[7193]);

        // The nominal seek (frame ÷ frame rate) would land two frames early — on frame 7191.
        var nominal = new VideoTiming(24000, 1001, true, 0, 0).SeekSecondsOf(7193)!.Value;
        times.Count(time => time < nominal).ShouldBe(7191);

        parts[0].Duration.ShouldNotBeNull().ShouldBe(times[7193] - times[0], 1e-9);
        parts[1].Duration.ShouldNotBeNull().ShouldBe(times[14386] - times[7193], 1e-9);
        parts[2].Duration.ShouldBeNull();
        PartPolicy.SeekSeconds(parts[1], new VideoTiming(24000, 1001, true, 0, 0)).ShouldBe(parts[1].Seek);
        PartPolicy.SeekSeconds(parts[0], new VideoTiming(24000, 1001, true, 0, 0)).ShouldBeNull();

        Should.Throw<ArgumentException>(() => PartPolicy.Place([new EncodePart(1, 0, 10), new EncodePart(2, 500, null)], Times(100)));
    }

    [Fact]
    public void The_encoded_video_must_have_every_source_frame_once_at_its_time()
    {
        var source = Times(1000, 2, 3);
        EncodeStagePolicy.CompareTimeline(source, [.. source.Select(time => time + 0.001)]).Passed.ShouldBeTrue();

        // The encode of that film: two frames twice, with the time of the frame before.
        var doubled = source.Take(600).Concat([source[598], source[599]]).Concat(source.Skip(600)).Order().ToList();
        var check = EncodeStagePolicy.CompareTimeline(source, doubled);
        check.Passed.ShouldBeFalse();
        check.EncodedFrames.ShouldBe(1002);
        check.RepeatedTimes.ShouldBe(2);
        check.Problem.ShouldBe("1,002 video frames instead of the source's 1,000");

        // Same count but one part placed a frame late.
        var late = source.Select((time, i) => i >= 500 ? time + Frame : time).ToList();
        var lateCheck = EncodeStagePolicy.CompareTimeline(source, late);
        lateCheck.Problem.ShouldNotBeNull().ShouldStartWith("video frame ");
        lateCheck.MaxDifferenceSeconds.ShouldBe(Frame, 0.002);
    }

    [Fact]
    public void A_frame_shown_twice_is_no_error_of_the_encode_when_the_source_shows_it_twice_too()
    {
        // Two films of 2026-11-27: the source's last frame has the time of the frame before, the encode kept the source's times exactly.
        var source = Times(1000);
        source[^1] = source[^2];
        var check = EncodeStagePolicy.CompareTimeline(source, source);
        check.Passed.ShouldBeTrue();
        check.RepeatedTimes.ShouldBe(0);
        check.SourceRepeatedTimes.ShouldBe(1);
        check.Describe().ShouldEndWith("; 1 frame(s) keep the time of the frame before, as in the source");

        // A frame shown twice where the source's frames each have their own time stays an error.
        var plain = Times(1000);
        var encoded = plain.ToList();
        encoded[500] = encoded[499];
        var twice = EncodeStagePolicy.CompareTimeline(plain, encoded);
        twice.Problem.ShouldBe("1 video frame(s) have the time of the frame before — shown twice");
        twice.SourceRepeatedTimes.ShouldBe(0);

        // The verifier counts such frames in any order (packets come in decode order) — a millisecond's rounding is no other time.
        EncodeStagePolicy.RepeatedTimes([2.0, 1.0, 1.0002, 3.0, 2.0]).ShouldBe(2);
        EncodeStagePolicy.RepeatedTimes([0.0, 0.083, 0.042]).ShouldBe(0);
    }

    [Fact]
    public void A_prepared_track_must_keep_its_packets_start_and_end()
    {
        var dts = new StreamTimes(1, 921_536, 0, 9829.72);
        EncodeStagePolicy.CompareTrack(dts, dts with { Packets = 921_536 }, copied: true).ShouldBeNull();
        EncodeStagePolicy.CompareTrack(dts, dts with { Packets = 921_000 }, copied: true).ShouldBe("921,000 packets instead of 921,536");

        // Converted DTS → AC-3: other packets, the AC-3 priming moves the start by a few milliseconds.
        var ac3 = new StreamTimes(1, 307_179, -0.005, 9829.715);
        EncodeStagePolicy.CompareTrack(dts, ac3, copied: false).ShouldBeNull();
        EncodeStagePolicy.CompareTrack(dts, ac3 with { First = 1.0 }, copied: false).ShouldBe("it starts at 1.000 s instead of 0.000 s");
        EncodeStagePolicy.CompareTrack(dts, ac3 with { End = 9000 }, copied: false).ShouldStartWith("it ends at");
        EncodeStagePolicy.CompareTrack(dts, ac3 with { Packets = 0 }, copied: false).ShouldBe("it is empty");
        EncodeStagePolicy.CompareTrack(dts with { Packets = 0 }, ac3 with { Packets = 0 }, copied: true).ShouldBeNull();
    }

    [Fact]
    public void Audio_stored_far_from_its_video_is_measured()
    {
        // Interleaved as mkvmerge writes it: audio and video of the same second side by side.
        var together = new InterleaveMeter(0, [1]);
        for (var second = 0; second < 300; second++)
        {
            together.Add(0, second);
            together.Add(1, second + 0.2);
        }

        together.Largest(1).ShouldNotBeNull().ShouldBeLessThan(EncodeStagePolicy.InterleaveLimit);

        // A film joined by FFmpeg: the audio up to 223 s written before the video of 130 s.
        var apart = new InterleaveMeter(0, [1]);
        for (var second = 0; second < 130; second++)
        {
            apart.Add(0, second);
            apart.Add(1, second);
            apart.Add(2, second); // a subtitle stream is not measured
        }

        for (var second = 130; second < 224; second++)
        {
            apart.Add(1, second);
        }

        for (var second = 130; second < 224; second++)
        {
            apart.Add(0, second);
        }

        apart.Largest(1).ShouldNotBeNull().ShouldBeGreaterThan(80);
        apart.Largest(2).ShouldBeNull();
        new InterleaveMeter(0, [1]).Largest(1).ShouldBeNull();
    }

    [Fact]
    public void A_tail_after_the_other_stream_has_ended_is_not_a_distance()
    {
        // A film whose last frame is at 6691.7 s while the sound goes on to 6698.4 s (the source is the same).
        var soundLonger = new InterleaveMeter(0, [1]);
        for (var second = 0; second < 300; second++)
        {
            soundLonger.Add(0, second);
            soundLonger.Add(1, second + 0.2);
        }

        for (var tenth = 1; tenth <= 67; tenth++)
        {
            soundLonger.Add(1, 299.2 + (tenth / 10.0));
        }

        soundLonger.Largest(1).ShouldNotBeNull().ShouldBeLessThan(1);

        // A commentary track that ends before the film.
        var pictureLonger = new InterleaveMeter(0, [1, 2]);
        for (var second = 0; second < 300; second++)
        {
            pictureLonger.Add(0, second);
            pictureLonger.Add(1, second + 0.2);
            if (second < 200)
            {
                pictureLonger.Add(2, second + 0.2);
            }
        }

        pictureLonger.Largest(2).ShouldNotBeNull().ShouldBeLessThan(1);

        // All the sound written before the picture is not a tail.
        var soundFirst = new InterleaveMeter(0, [1]);
        soundFirst.Add(0, 0);
        for (var second = 0; second < 300; second++)
        {
            soundFirst.Add(1, second);
        }

        for (var second = 1; second < 300; second++)
        {
            soundFirst.Add(0, second);
        }

        soundFirst.Largest(1).ShouldNotBeNull().ShouldBeGreaterThan(290);
    }

    [Fact]
    public void A_verification_sample_starts_half_way_between_two_frames_of_the_source()
    {
        // A film whose frame at 4142.388 s is at 4142.389 s in the encode; the sample started at
        // 4142.389 s took that frame from the encode only, and every picture was compared with the next one (VMAF 33.7).
        double[] decodeOrder = [4142.430, 4142.346, 4142.388, 4142.471, 4142.305];

        EncodeStagePolicy.SampleStart(decodeOrder, 4142.389).ShouldNotBeNull().ShouldBe(4142.409, 0.0005);
        EncodeStagePolicy.SampleStart(decodeOrder, 4142.388).ShouldNotBeNull().ShouldBe(4142.367, 0.0005); // on a frame: that frame is the first
        EncodeStagePolicy.SampleStart(decodeOrder, 4142.300).ShouldBeNull(); // no frame before it
        EncodeStagePolicy.SampleStart(decodeOrder, 4143.000).ShouldBeNull(); // no frame from it
    }

    [Fact]
    public void Times_that_go_back_are_counted_per_stream()
    {
        // A film whose source DTS track goes back in 4,025 places; the decode test reports each of them.
        var order = new TimestampOrder();
        double[] audio = [5441.237, 5441.243, 5441.664, 5441.749, 5442.246, 5442.197, 5442.208, 5442.880, 5442.825];
        for (var i = 0; i < audio.Length; i++)
        {
            order.Add(1, audio[i]);
            order.Add(0, -i); // another stream going back all the time
        }

        order.Backwards(1).ShouldBe(2);
        order.Backwards(0).ShouldBe(audio.Length - 1);
        order.Backwards(5).ShouldBe(0);
    }
}
