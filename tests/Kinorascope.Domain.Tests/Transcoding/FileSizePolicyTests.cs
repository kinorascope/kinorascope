using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Transcoding;
using Shouldly;
using Xunit;

namespace Kinorascope.Domain.Tests.Transcoding;

/// <summary>An encode's file in parts: the video and every track, always with the tracks ticked now.</summary>
public sealed class FileSizePolicyTests
{
    // A 2:18 h concert disc (the sizes of a real one, its Matroska statistics): PCM 2.0, TrueHD Atmos 7.1, AC-3 5.1, four PGS subtitles.
    private static readonly TimeSpan Length = TimeSpan.FromSeconds(8308);

    private static readonly HdrCapabilities AllTools = new(true, true, true);

    private static SourceTrack Audio(int index, string codec, int channels, long bytes, string? profile = null) =>
        new(index, TrackKind.Audio, codec, profile, channels, null, "eng", null, index == 1, false, bytes);

    private static SourceTrack Subtitle(int index, string language, long bytes) =>
        new(index, TrackKind.Subtitle, "hdmv_pgs_subtitle", null, 0, null, language, null, false, false, bytes);

    private static TranscodeSource Concert(long? videoBytes = 73_244_542_599) =>
        new(@"D:\Concerts\Night Orchestra (2017)\Night Orchestra (2017).mkv", 83_120_848_483, Length, "matroska,webm", 0,
            new VideoStreamInfo("hevc", "Main 10", 1920, 1080, 24, 10, null, null, null, HdrFormat.Sdr, null, null, "16:9", "progressive", null),
            199_392, videoBytes, null,
            [
                Audio(1, "pcm_s24le", 2, 2_392_704_000), Audio(2, "truehd", 8, 6_999_397_140), Audio(3, "ac3", 6, 398_785_536),
                Subtitle(4, "eng", 6_544_321), Subtitle(5, "ger", 7_193_710), Subtitle(6, "spa", 6_014_700), Subtitle(7, "fre", 6_181_048),
            ],
            0, 0, 41);

    private static TranscodePlan Plan(TranscodeSource source, TranscodeSettings settings)
    {
        var plan = TranscodePlanner.Plan(source, settings, AllTools);
        plan.IsSuccess.ShouldBeTrue();
        return plan.Value!;
    }

    [Fact]
    public void The_file_is_the_video_and_the_tracks_that_stay_and_the_tracks_left_out_count_apart()
    {
        // The settings of the concert's analysis: every track kept as it is, PCM and AC-3 unticked, only English subtitles.
        var settings = TranscodeSettings.Default with
        {
            Audio = AudioHandling.KeepAll,
            TrackChoices = [new TrackChoice(1, TrackAction.Drop), new TrackChoice(3, TrackAction.Drop)],
            ExcludedSubtitleLanguages = ["ger", "spa", "fre"],
        };
        var plan = Plan(Concert(), settings);

        var file = FileSizePolicy.Of(plan, 11_470_000_000);

        file.AudioBytes.ShouldBe(6_999_397_140);
        file.SubtitleBytes.ShouldBe(6_544_321);
        (file.AudioTracks, file.SubtitleTracks).ShouldBe((1, 1));
        file.TotalBytes.ShouldBe(11_470_000_000 + 6_999_397_140 + 6_544_321);
        (file.AudioBytes + file.SubtitleBytes).ShouldBe(plan.OtherStreamsBytes);
        file.LeftOutBytes.ShouldBe(2_392_704_000 + 398_785_536 + 7_193_710 + 6_014_700 + 6_181_048);
        file.SourceVideoBytes.ShouldBe(73_244_542_599);
        file.VideoChangePercent.ShouldBe(-84.34, 0.01);
        file.Tracks.Count.ShouldBe(7);
        file.Tracks.Single(track => track.Plan.Track.Index == 1).Bytes.ShouldBe(0);
        file.Tracks.Single(track => track.Plan.Track.Index == 1).SourceBytes.ShouldBe(2_392_704_000);
    }

    [Fact]
    public void A_converted_track_counts_at_its_new_rate_and_keeps_its_size_in_the_original()
    {
        var plan = Plan(Concert(), TranscodeSettings.Default with { Audio = AudioHandling.ConvertLarge });
        var trueHd = plan.Tracks.Tracks.Single(track => track.Track.Index == 2);
        trueHd.Action.ShouldBe(TrackAction.Convert);

        var size = FileSizePolicy.Of(plan, 11_470_000_000).Tracks.Single(track => track.Plan.Track.Index == 2);

        size.Bytes.ShouldBe(TargetSizePolicy.BytesFor(trueHd.Kbps!.Value, Length));
        size.SourceBytes.ShouldBe(6_999_397_140);
        size.Bytes.ShouldBeLessThan(size.SourceBytes / 5);
    }

    [Fact]
    public void Without_the_containers_count_the_originals_video_is_the_file_less_every_track()
    {
        var source = Concert(videoBytes: null);

        FileSizePolicy.SourceVideoBytes(source).ShouldBe(83_120_848_483 - source.Tracks.Sum(track => track.SizeBytes!.Value));
        FileSizePolicy.SourceVideoBytes(Concert()).ShouldBe(73_244_542_599);
    }

    [Fact]
    public void The_estimate_keeps_its_video_apart_from_the_tracks()
    {
        var settings = TranscodeSettings.Default with { Audio = AudioHandling.KeepAll, TrackChoices = [new TrackChoice(1, TrackAction.Drop)] };
        var plan = Plan(Concert(), settings);

        // The concert's x265 CRF 23 probe: ≈ 1.38 MB of video per second of film.
        var estimate = EstimatePolicy.Estimate(plan, 8, new SegmentMeasurement(3.3, 1_380_000, X265Preset.Slow));

        estimate.VideoBytes.ShouldBe(FileSizePolicy.VideoBytes(1_380_000, Length));
        estimate.ExpectedBytes.ShouldBe(estimate.VideoBytes + plan.OtherStreamsBytes);
        FileSizePolicy.Of(plan, estimate.VideoBytes).TotalBytes.ShouldBe(estimate.ExpectedBytes);
    }

    [Fact]
    public void The_films_video_is_the_share_of_the_originals_bytes_the_samples_keep_and_without_them_their_own_rate()
    {
        // A 100-minute film with 4.0 GB of video (≈ 667 kB/s); its six samples (120 s) hold 100 MB of the original — a quarter busier than the
        // film — and the encode keeps 80 MB of them.
        var film = TimeSpan.FromSeconds(6000);

        var rate = FileSizePolicy.FilmBytesPerSecond(80_000_000, 120, 100_000_000, 4_000_000_000, film);

        ((double)FileSizePolicy.VideoBytes(rate, film)).ShouldBe(3_200_000_000, 1);

        // The samples' own rate would make the film a quarter bigger; it is used only without the original's bytes.
        FileSizePolicy.FilmBytesPerSecond(80_000_000, 120, 0, 4_000_000_000, film).ShouldBe(80_000_000 / 120.0, 1e-6);
        FileSizePolicy.FilmBytesPerSecond(80_000_000, 120, 100_000_000, 0, film).ShouldBe(80_000_000 / 120.0, 1e-6);
        FileSizePolicy.FilmBytesPerSecond(80_000_000, 0, 0, 0, film).ShouldBe(0);
    }
}
