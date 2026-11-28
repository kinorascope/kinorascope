using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Transcoding;
using Shouldly;
using Xunit;

namespace Kinorascope.Domain.Tests.Transcoding;

/// <summary>Resumable encodes in parts and the plain quality scale.</summary>
public sealed class PartsAndQualityScaleTests
{
    private static readonly VideoTiming Film = new(24000, 1001, true, 0, 0);

    private static TranscodePlan Plan(TranscodeSettings? settings = null, VideoTiming? timing = null, long? frames = 172_000, HdrFormat hdr = HdrFormat.Sdr)
    {
        var video = new VideoStreamInfo("h264", null, 1920, 1080, 23.976, 8, null, null, null, hdr, null, null, "16:9", "progressive", null);
        SourceTrack[] tracks =
        [
            new(1, TrackKind.Audio, "dts", "DTS-HD MA", 8, 3_500_000, "eng", null, true, false, null),
            new(2, TrackKind.Audio, "ac3", null, 6, 448_000, "srp", null, false, false, null),
            new(3, TrackKind.Audio, "truehd", "Dolby TrueHD + Dolby Atmos", 8, null, "ger", null, false, false, null),
        ];
        var source = new TranscodeSource(@"D:\Movies HD\Redline Hollow (2023)\Redline Hollow (2023).mkv", 30_000_000_000, TimeSpan.FromHours(2), "matroska,webm", 0, video,
            frames, null, null, tracks, 0, 0, 12, timing ?? Film);
        return TranscodePlanner.Plan(source, settings ?? TranscodeSettings.Default, new HdrCapabilities(true, true, true)).Value;
    }

    [Fact]
    public void A_film_is_split_into_five_minute_parts_and_the_last_one_runs_to_the_end()
    {
        var parts = PartPolicy.Split(172_000, 24000 / 1001.0);

        // 5 min at 23.976 fps = 7193 frames; 172,000 frames → 23 parts, the last one between one and two part lengths.
        parts.Count.ShouldBe(23);
        parts[0].ShouldBe(new EncodePart(1, 0, 7193));
        parts[1].StartFrame.ShouldBe(7193);
        parts[^1].IsLast.ShouldBeTrue();
        parts[^1].StartFrame.ShouldBe(22 * 7193);
        (172_000 - parts[^1].StartFrame).ShouldBeInRange(7193, 2 * 7193);
        PartPolicy.Split(1000, 24).ShouldHaveSingleItem().IsLast.ShouldBeTrue();
    }

    [Theory]
    [InlineData(0.97, 1)] // 2160p keeps the processor busy: a second part would only cost memory
    [InlineData(0.90, 1)]
    [InlineData(0.78, 2)] // 1080p, 17 rows of blocks: three at once were as fast as one (12.7 / 12.8 fps) — never slower
    [InlineData(0.57, 2)] // 1920×800, 13 rows: ⌊1 ÷ share⌋ kept it at one part and lost +20 %
    [InlineData(0.50, 2)]
    [InlineData(0.46, 3)] // 1280×692, 11 rows: 1.5× with three
    [InlineData(0.35, 3)] // a 1280×532 film, 9 rows: 2.3× with three
    [InlineData(0.10, 3)] // never more than three on its own
    [InlineData(0.0, 1)] // nothing measured
    [InlineData(double.NaN, 1)]
    public void As_many_parts_run_at_once_as_one_parts_share_leaves_room_for_rounded_up(double share, int expected) =>
        PartPolicy.PartsAtOnce(share).ShouldBe(expected);

    [Fact]
    public void A_waiting_film_is_expected_to_be_encoded_faster_by_the_parts_that_run_at_once()
    {
        // A real run, three parts at once against one part's speed.
        PartPolicy.BlockRows(532).ShouldBe(9);
        PartPolicy.BlockRows(1080).ShouldBe(17);
        PartPolicy.ExpectedGain(532, 3).ShouldBe(2.2, 0.001);
        PartPolicy.ExpectedGain(692, 3).ShouldBe(1.5, 0.001);
        PartPolicy.ExpectedGain(800, 3).ShouldBe(1.2, 0.001);
        PartPolicy.ExpectedGain(1040, 3).ShouldBe(1.0, 0.001);
        PartPolicy.ExpectedGain(752, 3).ShouldBe(1.35, 0.001); // 12 rows: between the 11-row and the 13-row film
        PartPolicy.ExpectedGain(272, 3).ShouldBe(2.2, 0.001); // fewer than 9 rows count as 9
        PartPolicy.ExpectedGain(2160, 3).ShouldBe(1.0, 0.001);
        PartPolicy.ExpectedGain(532, 2).ShouldBe(1.6, 0.001); // two parts: half the extra of three
        PartPolicy.ExpectedGain(532, 1).ShouldBe(1);
        PartPolicy.ExpectedGain(0, 3).ShouldBe(1); // height unknown (a suggestion stored before)

        // The user's setting wins; when the app decides, the share measured for the picture's rows.
        PartPolicy.ExpectedPartsAtOnce(3, 1080).ShouldBe(3);
        PartPolicy.ExpectedPartsAtOnce(9, 1080).ShouldBe(PartPolicy.MostPartsAtOnceSetting);
        PartPolicy.ExpectedPartsAtOnce(0, 532).ShouldBe(3);
        PartPolicy.ExpectedPartsAtOnce(0, 692).ShouldBe(3);
        PartPolicy.ExpectedPartsAtOnce(0, 800).ShouldBe(2);
        PartPolicy.ExpectedPartsAtOnce(0, 1080).ShouldBe(2);
        PartPolicy.ExpectedPartsAtOnce(0, 2160).ShouldBe(1);
        PartPolicy.ExpectedPartsAtOnce(0, 0).ShouldBe(1);
    }

    [Fact]
    public void A_sample_that_ran_beside_others_counts_as_the_time_it_would_have_taken_alone()
    {
        // Analyse & suggest runs its samples at once; the suggestion keeps the speed of one part alone.
        PartPolicy.AloneSeconds(30, 532, 3).ShouldBe(22, 0.001); // three of a 9-row film: each at 2.2 ÷ 3 of its speed alone
        PartPolicy.AloneSeconds(30, 532, 2).ShouldBe(24, 0.001); // two: 1.6 ÷ 2
        PartPolicy.AloneSeconds(30, 1080, 2).ShouldBe(15, 0.001); // 17 rows gain nothing: each ran at half its speed
        PartPolicy.AloneSeconds(30, 532, 2.5).ShouldBe(30 * 1.9 / 2.5, 0.001); // on average 2.5 at once
        PartPolicy.AloneSeconds(30, 532, 1).ShouldBe(30);
    }

    [Fact]
    public void A_part_starts_half_a_frame_before_its_first_frame_counted_from_the_file_start()
    {
        PartPolicy.SeekSeconds(new EncodePart(1, 0, 7193), Film).ShouldBeNull();
        PartPolicy.SeekSeconds(new EncodePart(2, 7193, 7193), Film).ShouldNotBeNull().ShouldBe((7193 - 0.5) * 1001 / 24000, 1e-9);

        // Video that starts 0.5 s after the audio: the seek is shifted by the same amount (measured).
        var late = new VideoTiming(2997, 100, true, 0.5, 0.044);
        late.VideoOffsetSeconds.ShouldBe(0.456, 1e-9);
        PartPolicy.SeekSeconds(new EncodePart(2, 900, 900), late).ShouldNotBeNull().ShouldBe(0.456 + (899.5 * 100 / 2997), 1e-9);
    }

    [Fact]
    public void Two_pass_hdr10_plus_and_variable_frame_rate_encodes_run_in_one_piece()
    {
        PartPolicy.OnePieceReason(Plan()).ShouldBeNull();
        PartPolicy.OnePieceReason(Plan(TranscodeSettings.Default with { RateControl = RateControlMode.TargetSize, TargetSizeBytes = 8_000_000_000 }))
            .ShouldNotBeNull().ShouldContain("two passes");
        PartPolicy.OnePieceReason(Plan(timing: Film with { IsConstant = false })).ShouldNotBeNull().ShouldContain("variable");

        // Without a frame count the duration × frame rate is used.
        PartPolicy.EstimateFrames(Plan(frames: null).Source).ShouldBe((long)Math.Round(7200 * 24000 / 1001.0));
        PartPolicy.OnePieceReason(Plan(frames: null)).ShouldBeNull();

        // A container count far off duration × frame rate is stale (copied statistics tags of a cut file): the duration wins.
        PartPolicy.EstimateFrames(Plan(frames: 1_000_000).Source).ShouldBe((long)Math.Round(7200 * 24000 / 1001.0));
        PartPolicy.EstimateFrames(Plan(frames: 172_000).Source).ShouldBe(172_000);
    }

    [Theory]
    [InlineData(98.2, VisibleDifference.None)]
    [InlineData(95.2, VisibleDifference.VeryHardToSee)]
    [InlineData(91.0, VisibleDifference.SmallOnCloseLook)]
    [InlineData(85.0, VisibleDifference.Visible)]
    [InlineData(70.0, VisibleDifference.Clear)]
    public void A_vmaf_score_reads_as_a_visible_difference(double vmaf, VisibleDifference expected) =>
        QualityScale.Describe(vmaf).ShouldBe(expected);

    [Fact]
    public void The_distance_to_the_original_is_given_in_percent_and_just_noticeable_differences()
    {
        QualityScale.KeptPercent(95.2).ShouldBe(95.2);
        QualityScale.JndSteps(94).ShouldBe(1, 1e-9);
        QualityScale.JndSteps(100).ShouldBe(0);
    }

    [Fact]
    public void Copied_audio_is_identical_and_converted_audio_is_rated_by_its_bitrate_per_channel()
    {
        var audio = QualityScale.Audio(Plan().Tracks);

        audio.Count.ShouldBe(3);
        audio[0].Fidelity.ShouldBe(AudioFidelity.Transparent); // DTS-HD MA 7.1 → AC-3 640k 5.1 (107 kbit/s per channel)
        audio[0].IsDownmix.ShouldBeTrue();
        audio[1].Fidelity.ShouldBe(AudioFidelity.Identical); // AC-3 448k is copied
        audio[2].LosesObjectAudio.ShouldBeTrue(); // TrueHD Atmos → AC-3: the Atmos objects are lost

        var low = QualityScale.Audio(Plan(TranscodeSettings.Default with { SurroundKbps = 320 }).Tracks);
        low[0].Fidelity.ShouldBe(AudioFidelity.Audible); // 53 kbit/s per channel of AC-3
    }

    [Fact]
    public void Every_kept_audio_track_is_described_as_the_original_and_the_new_file()
    {
        var video = new VideoStreamInfo("h264", null, 1920, 1080, 23.976, 8, null, null, null, HdrFormat.Sdr, null, null, "16:9", "progressive", null);
        SourceTrack[] tracks =
        [
            new(1, TrackKind.Audio, "eac3", "Dolby Digital Plus + Dolby Atmos", 6, 768_000, "eng", null, true, false, null, 48_000),
            new(2, TrackKind.Audio, "truehd", "Dolby TrueHD + Dolby Atmos", 8, null, "eng", null, false, false, null, 48_000, 24),
            new(3, TrackKind.Audio, "ac3", null, 2, 192_000, "eng", "Commentary", false, false, null, 48_000),
        ];
        var source = new TranscodeSource(@"D:\Movies HD\Redline Hollow (2023)\Redline Hollow (2023).mkv", 30_000_000_000, TimeSpan.FromHours(2), "matroska,webm", 0, video,
            172_000, null, null, tracks, 0, 0, 12, Film);
        var plan = TranscodePlanner.Plan(source, TranscodeSettings.Default, new HdrCapabilities(true, true, true)).Value;

        var audio = QualityScale.CompareAudio(plan.Tracks);

        // E-AC-3 Atmos 768k is above the copy limit: AC-3 640k 5.1, the Atmos objects lost, every channel kept.
        audio[0].Original.ShouldBe(new AudioSide(new AudioFormat("Dolby Digital Plus", "E-AC-3", "Dolby Atmos", false), 6, 768, 48_000, null));
        audio[0].Converted.ShouldBe(new AudioSide(new AudioFormat("Dolby Digital", "AC-3", null, false), 6, 640, 48_000, null));
        audio[0].LostObjects.ShouldBe("Dolby Atmos");
        audio[0].Quality.IsDownmix.ShouldBeFalse();
        audio[0].LosslessToLossy.ShouldBeFalse();

        // TrueHD Atmos 7.1 24-bit: lossless becomes lossy, 7.1 becomes 5.1, the objects are lost.
        audio[1].Original.BitDepth.ShouldBe(24);
        audio[1].Converted.ShouldNotBeNull().Channels.ShouldBe(6);
        audio[1].Quality.IsDownmix.ShouldBeTrue();
        audio[1].LosslessToLossy.ShouldBeTrue();
        audio[1].LostObjects.ShouldBe("Dolby Atmos");

        // AC-3 2.0 192k is copied unchanged.
        audio[2].IsCopied.ShouldBeTrue();
        audio[2].Original.Kbps.ShouldBe(192);
        audio[2].LostObjects.ShouldBeNull();

        // The editor's orange notes leave the lost Atmos to the track's own description; the encode log keeps it.
        TrackPlanPolicy.ObjectAudioWarning(plan.Tracks.Tracks[0]).ShouldBe("Audio track 1 (E-AC-3 Atmos): Dolby Atmos is lost by the conversion to AC-3.");
        plan.Notes.ShouldContain("Audio track 1 (E-AC-3 Atmos): Dolby Atmos is lost by the conversion to AC-3.");
        TrackPlanPolicy.ObjectAudioWarning(plan.Tracks.Tracks[2]).ShouldBeNull();
    }

    [Theory]
    [InlineData(AudioCodec.Ac3, 48_000, 48_000)]
    [InlineData(AudioCodec.Ac3, 96_000, 48_000)]
    [InlineData(AudioCodec.Ac3, 44_100, 44_100)]
    [InlineData(AudioCodec.Eac3, 88_200, 48_000)]
    [InlineData(AudioCodec.Aac, 96_000, 96_000)]
    [InlineData(AudioCodec.Opus, 44_100, 48_000)]
    [InlineData(AudioCodec.Opus, null, 48_000)]
    [InlineData(AudioCodec.Ac3, null, null)]
    public void A_conversion_writes_the_supported_sample_rate_nearest_to_the_source(AudioCodec codec, int? source, int? expected) =>
        QualityScale.ConvertedSampleRate(codec, source).ShouldBe(expected);

    [Fact]
    public void Settings_are_the_same_when_only_the_order_of_their_lists_differs()
    {
        var stored = TranscodeSettings.Default with
        {
            TrackChoices = [new TrackChoice(3, TrackAction.Drop), new TrackChoice(1, TrackAction.Keep)],
            ExcludedAudioLanguages = ["ger", "fre"],
            ExcludedSubtitleLanguages = ["ita"],
        };
        var edited = TranscodeSettings.Default with
        {
            TrackChoices = [new TrackChoice(1, TrackAction.Keep), new TrackChoice(3, TrackAction.Drop)],
            ExcludedAudioLanguages = ["fra", "de"],
            ExcludedSubtitleLanguages = ["it"],
        };

        edited.SameAs(stored).ShouldBeTrue();
        (edited with { Quality = 24 }).SameAs(stored).ShouldBeFalse();
        (edited with { TrackChoices = [new TrackChoice(1, TrackAction.Drop), new TrackChoice(3, TrackAction.Drop)] }).SameAs(stored).ShouldBeFalse();
        (edited with { ExcludedSubtitleLanguages = [] }).SameAs(stored).ShouldBeFalse();
    }

    [Fact]
    public void The_search_estimates_how_many_probes_remain()
    {
        CrfSearchPolicy.RemainingProbes([], 95).ShouldBe((4, 6));
        CrfProbe Probe(double crf, double vmaf) => new(crf, vmaf, vmaf - 1, 1000, 20);

        // 24 passes, 27 fails → 25 and maybe 26.
        CrfSearchPolicy.RemainingProbes([Probe(21, 97), Probe(24, 95.8), Probe(27, 93.8)], 95).ShouldBe((2, 3));

        // 24 passes, 25 fails → done.
        CrfSearchPolicy.RemainingProbes([Probe(21, 97), Probe(24, 95.8), Probe(27, 93.8), Probe(25, 94.5)], 95).ShouldBe((0, 0));
    }
}
