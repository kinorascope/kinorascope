using Kinorascope.Domain.Bitrate;
using Kinorascope.Domain.Common;
using Shouldly;
using Xunit;

namespace Kinorascope.Domain.Tests.Bitrate;

/// <summary>Bitrate &amp; sound over time: the stored blocks, the zoom levels, the loudness math and the profile.</summary>
public sealed class BitrateTests
{
    private static readonly DateTime Now = new(2026, 11, 20, 14, 0, 0, DateTimeKind.Utc);

    /// <summary>A 25 fps clip of <paramref name="seconds"/> s: a key frame every 2 s (40 KB), other frames 5 KB, the middle second 10× bigger.</summary>
    private static MeasuredFrames Clip(int seconds, double start = 1.4)
    {
        var count = seconds * 25;
        var times = new double[count];
        var sizes = new int[count];
        var keys = new bool[count];
        for (var i = 0; i < count; i++)
        {
            times[i] = i / 25.0;
            keys[i] = i % 50 == 0;
            sizes[i] = (keys[i] ? 40_000 : 5_000) * (i / 25 == seconds / 2 ? 10 : 1);
        }

        return new MeasuredFrames(25, start, times, sizes, keys);
    }

    /// <summary>A 25 fps clip of <paramref name="seconds"/> s whose every frame of a second has <paramref name="frameBytes"/> of that second.</summary>
    private static MeasuredFrames Steady(int seconds, Func<int, int> frameBytes)
    {
        var count = seconds * 25;
        return new MeasuredFrames(25, 0, [.. Enumerable.Range(0, count).Select(i => i / 25.0)], [.. Enumerable.Range(0, count).Select(i => frameBytes(i / 25))],
            [.. Enumerable.Range(0, count).Select(i => i % 50 == 0)]);
    }

    private static byte[] Tone(int blocks, double lufs, int silentFrom = int.MaxValue) =>
        [.. Enumerable.Range(0, blocks).Select(i => i >= silentFrom ? LoudnessScale.Silence : LoudnessScale.ToByte(lufs))];

    private static BitrateFileFacts Facts(double duration) =>
        new(0, "hevc", 1920, 1080, 25, duration, false,
        [
            new AudioTrackInfo(0, 1, "eng", null, "ac3", 6, true),
            new AudioTrackInfo(1, 2, "srp", "Commentary", "aac", 2, false),
        ]);

    private static BitrateSubject Subject(long size = 1_000_000) =>
        new(MediaFileId.New(), MediaItemId.New(), @"E:\Series\Show\S01E01.mkv", "Show S01E01", size, Now.AddDays(-1));

    [Fact]
    public void Both_stored_forms_give_the_same_seconds_and_the_frame_form_every_frame_back()
    {
        var frames = Clip(60);

        var perFrame = BitrateBlocks.DecodeVideo(BitrateBlocks.EncodeVideo(frames, 60, BitrateDetail.PerFrame), 60, 25);
        var perSecond = BitrateBlocks.DecodeVideo(BitrateBlocks.EncodeVideo(frames, 60, BitrateDetail.PerSecond), 60, 25);

        perFrame.Frames.ShouldNotBeNull();
        perFrame.Frames.Sizes.ShouldBe(frames.Sizes);
        perFrame.Frames.Keys.ShouldBe(frames.Keys);
        perFrame.Frames.Times[100].ShouldBe(4.0, 1e-9);
        perSecond.Frames.ShouldBeNull();
        perSecond.SecondBytes.ShouldBe(perFrame.SecondBytes);
        perSecond.SecondFrames.ShouldAllBe(count => count == 25);
        perSecond.SecondKeys.Sum().ShouldBe(30);
        perSecond.TotalBytes.ShouldBe(frames.Sizes.Sum(size => (long)size));
        perSecond.AverageKbps.ShouldBe(perSecond.TotalBytes * 8 / 1000.0 / 60, 1e-6);
    }

    [Fact]
    public void Loudness_blocks_round_trip_and_odd_values_are_silence()
    {
        LoudnessScale.ToByte(-23.4).ShouldBe((byte)47);
        LoudnessScale.ToLufs(47).ShouldBe(-23.5);
        LoudnessScale.ToByte(double.NegativeInfinity).ShouldBe(LoudnessScale.Silence);
        LoudnessScale.ToByte(double.NaN).ShouldBe(LoudnessScale.Silence);
        LoudnessScale.IsSound(LoudnessScale.ToByte(-120.7)).ShouldBeFalse();
        LoudnessScale.ToByte(-140).ShouldBe(LoudnessScale.Silence);
        LoudnessScale.IsSound(LoudnessScale.ToByte(-69.5)).ShouldBeTrue();
        LoudnessScale.IsSound(LoudnessScale.ToByte(-70.5)).ShouldBeFalse();

        var tracks = new[] { new MeasuredLoudness(0, Tone(600, -20)), new MeasuredLoudness(2, Tone(10, -30)) };
        var decoded = BitrateBlocks.DecodeAudio(BitrateBlocks.EncodeAudio(tracks));
        decoded.Select(t => t.AudioIndex).ShouldBe([0, 2]);
        decoded[0].Momentary.ShouldBe(tracks[0].Momentary);
        BitrateBlocks.DecodeAudio([]).ShouldBeEmpty();
    }

    [Fact]
    public void The_level_keeps_three_pixels_per_point()
    {
        BitrateSeriesPolicy.Level(10, 1000, 24).ShouldBe(new ChartLevel(true, 0));
        BitrateSeriesPolicy.Level(13, 1000, 24).ShouldBe(new ChartLevel(true, 0));
        BitrateSeriesPolicy.Level(14, 1000, 24).ShouldBe(new ChartLevel(false, 1));
        BitrateSeriesPolicy.Level(600, 1000, 24).ShouldBe(new ChartLevel(false, 2));
        BitrateSeriesPolicy.Level(3203, 1000, 24).ShouldBe(new ChartLevel(false, 10));
        BitrateSeriesPolicy.Level(8931, 1000, 24).ShouldBe(new ChartLevel(false, 30));
        BitrateSeriesPolicy.Level(8931, 300, 24).ShouldBe(new ChartLevel(false, 120));
    }

    [Fact]
    public void A_bucket_has_its_average_and_the_band_of_its_seconds()
    {
        var series = BitrateSeries.FromFrames(Clip(60), 60, keepFrames: false);

        var seconds = BitrateSeriesPolicy.Rate(series, 0, 60, 1);
        seconds.Count.ShouldBe(60);
        seconds[30].Value.ShouldBe(10 * seconds[28].Value, 1e-6);

        var buckets = BitrateSeriesPolicy.Rate(series, 0, 60, 10);
        buckets.Count.ShouldBe(6);
        buckets[3].Start.ShouldBe(30);
        buckets[3].High.ShouldBe(seconds[30].Value, 1e-6);
        buckets[3].Low.ShouldBe(Math.Min(seconds[31].Value, seconds[32].Value), 1e-6);
        buckets[3].Value.ShouldBe(seconds.Skip(30).Take(10).Average(p => p.Value), 1e-6);

        var frames = BitrateSeriesPolicy.FramePoints(BitrateSeries.FromFrames(Clip(60), 60, true).Frames!, 2, 3, 25);
        frames.Count.ShouldBe(26); // the frame before the range is drawn too (its bar reaches into the view)
        frames.Single(f => f.IsKey).Number.ShouldBe(51);
        frames[0].Start.ShouldBe(1.96, 1e-9);
        frames[^1].Value.ShouldBe(5_000 / 1024.0, 1e-9);
    }

    [Fact]
    public void Gated_loudness_follows_bs1770_and_a_bucket_is_its_mean_energy()
    {
        // Ten minutes at −20 and ten at −40: the relative gate (−10 LU under the mean) drops the quiet half.
        var momentary = Tone(6000, -20).Concat(Tone(6000, -40)).ToArray();
        BitrateSeriesPolicy.Gated(momentary, 0, 1200)!.Value.ShouldBe(-20, 0.01);
        BitrateSeriesPolicy.Gated(momentary, 600, 1200)!.Value.ShouldBe(-40, 0.01);
        BitrateSeriesPolicy.Gated(Tone(100, -90), 0, 10).ShouldBeNull();

        var points = BitrateSeriesPolicy.Loudness(momentary, 590, 610, 10);
        points.Count.ShouldBe(3);
        points[0].Lufs!.Value.ShouldBe(-20, 0.01);
        points[1].Lufs!.Value.ShouldBe(-40, 0.01);
        (points[0].Low, points[0].High).ShouldBe((-20.0, -20.0));

        // Mixed bucket: the mean energy, not the mean of the numbers.
        var mixed = BitrateSeriesPolicy.Loudness(Tone(5, -20).Concat(Tone(5, -40)).ToArray(), 0, 1, 1);
        mixed.Single().Lufs!.Value.ShouldBe(-20 - (10 * Math.Log10(2)), 0.05);
        BitrateSeriesPolicy.Loudness(Tone(10, -20, silentFrom: 0), 0, 1, 1).Single().Lufs.ShouldBeNull();
    }

    [Fact]
    public void The_loudness_range_of_a_steady_tone_is_nearly_zero_and_of_two_levels_their_distance()
    {
        BitrateSeriesPolicy.Range(Tone(3000, -23))!.Value.ShouldBe(0, 0.01);
        var two = Tone(3000, -18).Concat(Tone(3000, -30)).ToArray();
        BitrateSeriesPolicy.Range(two)!.Value.ShouldBe(12, 1);
        BitrateSeriesPolicy.Range(Tone(20, -23)).ShouldBeNull();
    }

    [Fact]
    public void The_figures_of_a_range_name_its_peaks_key_frames_and_loudness()
    {
        var series = BitrateSeries.FromFrames(Clip(60), 60, keepFrames: true);
        var momentary = Tone(600, -24).ToArray();
        momentary[453] = LoudnessScale.ToByte(-8);

        var whole = BitrateSeriesPolicy.Figures(series, momentary, 0, 60, series.Frames);
        whole.HighestAt.ShouldBe(30);
        whole.LargestFrameBytes.ShouldBe(400_000);
        whole.LargestFrameNumber.ShouldBe(30 * 25 + 1);
        whole.LargestFrameIsKey.ShouldBeTrue();
        whole.KeyFrames.ShouldBe(30);
        whole.Frames.ShouldBe(1500);
        whole.KeySpacing(25)!.Value.ShouldBe(2, 1e-9);
        whole.LoudestLufs.ShouldBe(-8);
        whole.LoudestAt.ShouldBe(45.3, 1e-9);
        whole.AverageKbps.ShouldBe(series.AverageKbps, 1e-6);

        var perSecond = BitrateSeries.FromFrames(Clip(60), 60, keepFrames: false);
        var part = BitrateSeriesPolicy.Figures(perSecond, null, 10, 20, null);
        part.LargestFrameBytes.ShouldBeNull();
        part.KeyFrames.ShouldBe(5);
        part.Frames.ShouldBe(250);
        part.GatedLufs.ShouldBeNull();
    }

    [Fact]
    public void The_weakest_minute_is_the_lowest_sixty_whole_seconds_in_a_row_and_a_black_second_does_not_decide_it()
    {
        // Four minutes at 25 × 4 KB a second (800 kbit/s), a quarter of it from 1:40 to 2:40, one black second at 0:30.
        var series = BitrateSeries.FromFrames(Steady(240, second => second is >= 100 and < 160 ? 1_000 : second == 30 ? 10 : 4_000), 240, keepFrames: false);

        var weakest = BitrateSeriesPolicy.WeakestMinute(series, 0, 240)!.Value;
        weakest.At.ShouldBe(100);
        weakest.Kbps.ShouldBe(200, 0.001);
        var figures = BitrateSeriesPolicy.Figures(series, null, 0, 240, null);
        figures.LowestKbps.ShouldBe(2.0);
        figures.LowestAt.ShouldBe(30);
        figures.WeakestMinuteKbps.ShouldBe(200.0);
        figures.WeakestMinuteAt.ShouldBe(100);

        // A view: its own weakest minute (1:30–2:30 holds ten weak seconds and fifty full ones); shorter than a minute — none.
        var inView = BitrateSeriesPolicy.WeakestMinute(series, 150, 230)!.Value;
        (inView.At, Math.Round(inView.Kbps, 3)).ShouldBe((150.0, 700.0));
        BitrateSeriesPolicy.WeakestMinute(series, 10, 69.5).ShouldBeNull();
        BitrateSeriesPolicy.Figures(series, null, 10, 69.5, null).WeakestMinuteKbps.ShouldBeNull();
        BitrateSeriesPolicy.Peaks(series).ShouldBe(((double?)800.0, (double?)200.0));
    }

    [Fact]
    public void A_measurement_keeps_its_highest_second_and_weakest_minute()
    {
        var frames = Steady(150, second => second == 70 ? 20_000 : second < 60 ? 2_000 : 4_000);

        var profile = BitrateProfile.Record(Subject(), Facts(150.4), frames, [], BitrateDetail.PerSecond, Now, TimeSpan.FromSeconds(2));

        profile.HasPeaks.ShouldBeTrue();
        profile.HighestKbps.ShouldBe(4000.0);
        profile.WeakestMinuteKbps.ShouldBe(400.0);
        profile.KeepPeaks();
        profile.HighestKbps.ShouldBe(4000.0);
        profile.WeakestMinuteKbps.ShouldBe(400.0);
        BitrateProfile.Record(Subject(), Facts(30), Steady(30, _ => 4_000), [], BitrateDetail.PerFrame, Now, TimeSpan.FromSeconds(1)).WeakestMinuteKbps.ShouldBeNull();
    }

    [Fact]
    public void A_partial_last_second_is_never_the_lowest()
    {
        var frames = Clip(10);
        var cut = new MeasuredFrames(25, 0, [.. frames.Times.Take(240)], [.. frames.Sizes.Take(240)], [.. frames.Keys.Take(240)]);
        var series = BitrateSeries.FromFrames(cut, 9.6, keepFrames: false);
        series.Seconds.ShouldBe(10);
        BitrateSeriesPolicy.Figures(series, null, 0, 9.6, null).LowestAt.ShouldNotBe(9);
    }

    [Fact]
    public void A_film_in_parts_is_one_time_line()
    {
        var first = BitrateSeries.FromFrames(Clip(30), 29.5, keepFrames: true);
        var second = BitrateSeries.FromFrames(Clip(20), 20, keepFrames: true);

        var joined = BitrateSeries.Join([first, second]);

        joined.PartStarts.ShouldBe([0.0, 30.0]);
        joined.Seconds.ShouldBe(50);
        joined.TotalFrames.ShouldBe(1250);
        joined.Frames!.Times[750].ShouldBe(30, 1e-9);
        var loudness = BitrateSeries.JoinLoudness([(first, Tone(295, -20)), (second, null)]);
        loudness.Count.ShouldBe(500);
        loudness[299].ShouldBe(LoudnessScale.Silence);
        loudness[300].ShouldBe(LoudnessScale.Silence);
        loudness[0].ShouldBe(LoudnessScale.ToByte(-20));
    }

    [Fact]
    public void A_profile_is_the_files_only_while_size_and_last_write_are_the_measured_ones()
    {
        var subject = Subject();
        var profile = BitrateProfile.Record(subject, Facts(60), Clip(60), [new MeasuredLoudness(0, Tone(600, -23))], BitrateDetail.PerSecond, Now, TimeSpan.FromSeconds(6));

        profile.Role.ShouldBe(BitrateProfileRole.Current);
        profile.IsCurrentFor(subject.SizeBytes, subject.LastWriteUtc).ShouldBeTrue();
        profile.IsCurrentFor(subject.SizeBytes + 1, subject.LastWriteUtc).ShouldBeFalse();
        profile.IsCurrentFor(subject.SizeBytes, subject.LastWriteUtc.AddSeconds(1)).ShouldBeFalse();
        profile.FrameCount.ShouldBe(1500);
        profile.KeyFrames.ShouldBe(30);
        profile.StartSeconds.ShouldBe(1.4);
        profile.StoredBytes.ShouldBe(profile.Video.LongLength + profile.Audio.LongLength);
        profile.Series().Frames.ShouldBeNull();

        var track = profile.Tracks.Single(t => t.AudioIndex == 0);
        track.IsMeasured.ShouldBeTrue();
        track.IntegratedLufs!.Value.ShouldBe(-23, 0.01);
        track.EndSeconds!.Value.ShouldBe(60, 1e-9);
        profile.Tracks.Single(t => t.AudioIndex == 1).IsMeasured.ShouldBeFalse();

        profile.AddLoudness([new MeasuredLoudness(1, Tone(600, -30))], TimeSpan.FromSeconds(4));
        profile.Loudness().Select(l => l.AudioIndex).ShouldBe([0, 1]);
        profile.Tracks.Single(t => t.AudioIndex == 1).IntegratedLufs!.Value.ShouldBe(-30, 0.01);
        profile.Took.ShouldBe(TimeSpan.FromSeconds(10));

        profile.MarkEarlier();
        profile.Role.ShouldBe(BitrateProfileRole.Earlier);
    }

    [Fact]
    public void An_encodes_graph_becomes_the_library_files_when_the_same_file_was_put_there()
    {
        var outside = new BitrateSubject(null, null, @"G:\Encodes\Lantern Quay (2014)\Lantern Quay (2014) [x265].mkv", "Lantern Quay (2014) [x265]", 812_345_678, Now.AddHours(-3));
        var profile = BitrateProfile.Record(outside, Facts(60), Clip(60), [], BitrateDetail.PerSecond, Now, TimeSpan.FromSeconds(6));
        var library = new BitrateSubject(MediaFileId.New(), MediaItemId.New(), @"F:\Films\Lantern Quay (2014)\Lantern Quay (2014).mkv", "Lantern Quay (2014)",
            outside.SizeBytes, outside.LastWriteUtc);

        Should.Throw<DomainException>(() => profile.AttachTo(library with { SizeBytes = library.SizeBytes + 1 }));
        Should.Throw<DomainException>(() => profile.AttachTo(library with { FileId = null }));

        profile.AttachTo(library);

        profile.FileId.ShouldBe(library.FileId);
        profile.ItemId.ShouldBe(library.ItemId);
        profile.Path.ShouldBe(library.Path);
        profile.Title.ShouldBe("Lantern Quay (2014)");
        profile.Role.ShouldBe(BitrateProfileRole.Current);
        Should.Throw<DomainException>(() => profile.AttachTo(library));
    }
}
