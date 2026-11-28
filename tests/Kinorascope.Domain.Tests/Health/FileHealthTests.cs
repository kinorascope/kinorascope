using Kinorascope.Domain.Common;
using Kinorascope.Domain.Health;
using Shouldly;
using Xunit;

namespace Kinorascope.Domain.Tests.Health;

/// <summary>File health: the thresholds, FFmpeg's real errors against its harmless messages, the record.</summary>
public sealed class FileHealthTests
{
    private static readonly DateTime Now = new(2026, 10, 19, 20, 0, 0, DateTimeKind.Utc);

    private static readonly DecodeWindow[] Clean = [.. Enumerable.Range(0, 6).Select(i => new DecodeWindow(i * 900, 0, null, -25 - i, -20))];

    private static HealthMeasurement Measure(
        ContainerFacts? container = null, ZeroScan? zeros = null, StreamEnds? ends = null, IReadOnlyList<DecodeWindow>? windows = null,
        string extension = "avi", int audioChannels = 2, double? expectedMinutes = null, bool episode = false, bool hasVideo = true) =>
        new(extension, container ?? new ContainerFacts(ContainerKind.Avi, HasSeekIndex: true), zeros ?? new ZeroScan(68, 0, null, false),
            ends ?? new StreamEnds(6000, 6000, 5999), windows ?? Clean, hasVideo, audioChannels, expectedMinutes, episode);

    private static HealthFindingKind[] Kinds(HealthMeasurement measurement) => [.. FileHealthPolicy.Evaluate(measurement).Select(finding => finding.Kind)];

    private static string Sample(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Samples", "health", name + ".txt"));

    [Fact]
    public void A_good_file_has_no_finding()
    {
        FileHealthPolicy.Evaluate(Measure()).ShouldBeEmpty();
        FileHealthPolicy.Evaluate(Measure(expectedMinutes: 100)).ShouldBeEmpty(); // 100 min = TMDB's runtime
    }

    [Fact]
    public void Zeros_from_one_percent_or_at_the_start_are_a_problem_and_only_the_last_blocks_a_warning()
    {
        // A film with 67 % zeros from 1.5 % of the file.
        var zeroed = FileHealthPolicy.Evaluate(Measure(zeros: new ZeroScan(68, 46, 0.015, false))).First();
        (zeroed.Kind, zeroed.Severity, zeroed.AtSeconds).ShouldBe((HealthFindingKind.ZeroFilled, HealthSeverity.Problem, (double?)90));
        FileHealthPolicy.Evaluate(Measure(zeros: new ZeroScan(64, 1, 0.99, false))).Single().Severity.ShouldBe(HealthSeverity.Problem); // 1.6 %
        FileHealthPolicy.Evaluate(Measure(zeros: new ZeroScan(200, 1, 0.995, false))).Single().Severity.ShouldBe(HealthSeverity.Warning); // 0.5 %

        // The first disc of a film in two parts: only the last blocks are zeros where the index should be — the picture is whole: a warning, and the remux.
        Kinds(Measure(container: new ContainerFacts(ContainerKind.Avi, HasSeekIndex: false), zeros: new ZeroScan(64, 0, 0.9996, false, EndsWithZeros: true)))
            .ShouldBe([HealthFindingKind.ZeroFilled, HealthFindingKind.NoSeekIndex]);
        FileHealthPolicy.Evaluate(Measure(container: new ContainerFacts(ContainerKind.Zeros), zeros: new ZeroScan(68, 68, 0, true))).First()
            .ShouldBe(new HealthFinding(HealthFindingKind.ZeroFilled, HealthSeverity.Problem, Share: 1, Value: 0, Detail: "start"));
    }

    [Fact]
    public void A_cut_off_picture_and_early_ends_are_found_and_a_missing_index_tail_is_only_a_note()
    {
        // An episode of an old anthology show: the movi list goes 92 MB past the end; TMDB says 26 minutes, the file 13.3.
        var zone = Kinds(Measure(container: new ContainerFacts(ContainerKind.Avi, false, MissingPictureBytes: 92_088_906), ends: new StreamEnds(798, 798, 798),
            expectedMinutes: 26, episode: true));
        zone.ShouldBe([HealthFindingKind.CutOff, HealthFindingKind.LengthDiffers], ignoreOrder: true);

        // A film whose video ends at 5,602 s of 5,887 (the zeros at the end).
        Kinds(Measure(ends: new StreamEnds(5887, 5602, 5603))).ShouldBe([HealthFindingKind.VideoEndsEarly]);

        // Two films with 80 B – 3 KB of the index tail missing, the picture complete — they play fine.
        var tail = FileHealthPolicy.Evaluate(Measure(container: new ContainerFacts(ContainerKind.Avi, true, MissingIndexBytes: 3124))).Single();
        (tail.Kind, tail.Severity).ShouldBe((HealthFindingKind.IndexTailMissing, HealthSeverity.Note));

        // The audio ends 26 s before the video (credits) — normal; 25 minutes earlier (the zero-filled film) — a warning.
        Kinds(Measure(ends: new StreamEnds(9376, 9376, 9350))).ShouldBeEmpty();
        Kinds(Measure(ends: new StreamEnds(6104, 6104, 4905))).ShouldBe([HealthFindingKind.AudioEndsEarly]);
        Kinds(Measure(hasVideo: false)).ShouldBe([HealthFindingKind.NoVideo]);
    }

    [Fact]
    public void A_film_more_than_ten_percent_off_tmdb_and_an_episode_under_seventy_percent_are_warnings()
    {
        // ± 10 % for films.
        Kinds(Measure(ends: new StreamEnds(89 * 60, 89 * 60, 89 * 60), expectedMinutes: 100)).ShouldBe([HealthFindingKind.LengthDiffers]);
        Kinds(Measure(ends: new StreamEnds(111 * 60, 111 * 60, 111 * 60), expectedMinutes: 100)).ShouldBe([HealthFindingKind.LengthDiffers]); // extended cut
        Kinds(Measure(ends: new StreamEnds(91 * 60, 91 * 60, 91 * 60), expectedMinutes: 100)).ShouldBeEmpty();
        Kinds(Measure(ends: new StreamEnds(40 * 60, 40 * 60, 40 * 60), expectedMinutes: 50, episode: true)).ShouldBeEmpty(); // 80 %
        Kinds(Measure(ends: new StreamEnds(80 * 60, 80 * 60, 80 * 60), expectedMinutes: 50, episode: true)).ShouldBeEmpty(); // a longer episode counts not
        var length = FileHealthPolicy.Evaluate(Measure(ends: new StreamEnds(1596, 1596, 1596), expectedMinutes: 53, episode: true)).Single();
        (length.Value, length.Expected).ShouldBe(((double?)26.6, (double?)53));
    }

    [Fact]
    public void A_film_in_parts_is_measured_whole_and_a_missing_part_is_found_by_the_names()
    {
        // A film in two parts, a real check: CD1 82.6 + CD2 74.1 min = TMDB's 157 — each part alone was "half the film".
        FileHealthPolicy.EvaluateFilm([new("Orvik (2001) CD1", 82.6 * 60), new("Orvik (2001) CD2", 74.1 * 60)], 157).ShouldBeEmpty();
        FileHealthPolicy.EvaluateFilm([new("Velvet Hours (1962).part1", 4600), new("Velvet Hours (1962).part2", 4600)], 153).ShouldBeEmpty();

        // A film in three parts is the 176-min extended cut.
        var threeParts = FileHealthPolicy.EvaluateFilm(
            [new("Harbour Kings (2007) CD1", 57.9 * 60), new("Harbour Kings (2007) CD2", 56.5 * 60), new("Harbour Kings (2007) CD3", 61.5 * 60)], 157).Single();
        (threeParts.Kind, threeParts.Severity, threeParts.Detail).ShouldBe((HealthFindingKind.LengthDiffers, HealthSeverity.Warning, "3"));
        (threeParts.Value, threeParts.Expected).ShouldBe(((double?)175.9, (double?)157));

        // A part whose check failed: no length; one file's length is Evaluate's.
        FileHealthPolicy.EvaluateFilm([new("Orvik (2001) CD1", 4956), new("Orvik (2001) CD2", null)], 157).ShouldBeEmpty();
        FileHealthPolicy.EvaluateFilm([new("Moss Hunter (2003)", 88 * 60)], 100).ShouldBeEmpty();

        // A gap in the numbers and a disc alone are a missing part; a title's "Part 2" and a DVD9 release are not.
        var gap = FileHealthPolicy.EvaluateFilm([new("Movie (2000) CD1", 3000), new("Movie (2000) CD3", 3000)], null).Single();
        (gap.Kind, gap.Severity, gap.Value, gap.Detail).ShouldBe((HealthFindingKind.PartMissing, HealthSeverity.Warning, (double?)3, "2"));
        FileHealthPolicy.EvaluateFilm([new("Movie (2000) CD2", 3000)], null).Single().Detail.ShouldBe("1");
        var alone = FileHealthPolicy.EvaluateFilm([new("Movie (2000).cd1", 3000)], null).Single();
        (alone.Kind, alone.Value, alone.Detail).ShouldBe((HealthFindingKind.PartMissing, (double?)1, string.Empty));
        FileHealthPolicy.EvaluateFilm([new("Elowen Marsh And The Silent Crown - Part 2", 7800)], 130).ShouldBeEmpty();
        FileHealthPolicy.EvaluateFilm([new("Movie (2005) DVD9", 7800)], null).ShouldBeEmpty();
        FileHealthPolicy.EvaluateFilm([new("Movie (2000) A", 3000), new("Movie (2000) B", 3000)], null).ShouldBeEmpty(); // not numbered
    }

    [Fact]
    public void Decode_errors_in_two_windows_are_a_problem_and_in_one_a_warning()
    {
        DecodeWindow[] one = [.. Clean.Select((window, i) => i == 2 ? window with { Errors = 3, FirstError = "[h264] error while decoding MB 5 7" } : window)];
        var warning = FileHealthPolicy.Evaluate(Measure(windows: one)).Single();
        (warning.Kind, warning.Severity, warning.AtSeconds, warning.Value, warning.Expected).ShouldBe((HealthFindingKind.DecodeErrors, HealthSeverity.Warning, (double?)1800, (double?)1, (double?)6));
        DecodeWindow[] two = [.. Clean.Select((window, i) => i >= 4 ? window with { Errors = 1 } : window)];
        FileHealthPolicy.Evaluate(Measure(windows: two)).Single().Severity.ShouldBe(HealthSeverity.Problem);
        var full = FileHealthPolicy.Evaluate(Measure() with { Level = HealthCheckLevel.Full, FullErrors = 12, FullFirstErrorAt = 4321, FullFirstError = "x" }).Single();
        (full.Severity, full.AtSeconds, full.Value).ShouldBe((HealthSeverity.Problem, (double?)4321, (double?)12));
    }

    [Fact]
    public void The_audio_is_checked_for_silence_dual_mono_mono_and_a_very_quiet_track()
    {
        Kinds(Measure(windows: [.. Clean.Select(window => window with { LoudnessLufs = -70 })])).ShouldBe([HealthFindingKind.AudioSilent]);
        Kinds(Measure(windows: [.. Clean.Select(window => window with { LeftRightPeakDb = -91 })])).ShouldBe([HealthFindingKind.DualMono]);
        Kinds(Measure(audioChannels: 1, windows: [.. Clean.Select(window => window with { LeftRightPeakDb = null })])).ShouldBe([HealthFindingKind.MonoOnly]);
        Kinds(Measure(windows: [.. Clean.Select(window => window with { LoudnessLufs = -45 })])).ShouldBe([HealthFindingKind.VeryQuiet]);
        Kinds(Measure(audioChannels: 0, windows: [.. Clean.Select(window => window with { LoudnessLufs = null })])).ShouldBeEmpty();

        // A track the decoder cannot open (an episode in OGM: Vorbis without its headers) is a problem, and nothing else is said of it.
        var unreadable = FileHealthPolicy.Evaluate(Measure(audioChannels: 0, windows: [.. Clean.Select(window => window with { LoudnessLufs = null })]) with
        {
            AudioError = "vorbis: Extradata missing",
        }).Single();
        (unreadable.Kind, unreadable.Severity, unreadable.Detail).ShouldBe((HealthFindingKind.AudioUnreadable, HealthSeverity.Problem, "vorbis: Extradata missing"));
    }

    [Fact]
    public void A_missing_seek_index_is_a_warning_only_in_a_complete_file_and_a_wrong_extension_a_note()
    {
        Kinds(Measure(container: new ContainerFacts(ContainerKind.Avi, HasSeekIndex: false))).ShouldBe([HealthFindingKind.NoSeekIndex]);
        Kinds(Measure(container: new ContainerFacts(ContainerKind.Avi, HasSeekIndex: false), zeros: new ZeroScan(68, 4, 0.95, false)))
            .ShouldBe([HealthFindingKind.ZeroFilled]); // the index is gone because the download never finished

        var named = FileHealthPolicy.Evaluate(Measure(container: new ContainerFacts(ContainerKind.Matroska, true))).Single();
        (named.Kind, named.Severity, named.Detail).ShouldBe((HealthFindingKind.WrongExtension, HealthSeverity.Note, "mkv"));
        Kinds(Measure(container: new ContainerFacts(ContainerKind.Mp4), extension: "m4v")).ShouldBeEmpty();
        Kinds(Measure(container: new ContainerFacts(ContainerKind.MpegTs), extension: "mp4")).ShouldBe([HealthFindingKind.WrongExtension]); // a transport stream named .mp4
        Kinds(Measure(container: new ContainerFacts(ContainerKind.Cdxa))).ShouldBeEmpty(); // a VCD .dat: no extension offered
        Kinds(Measure(container: new ContainerFacts(ContainerKind.Mp4, TrailingBytes: 423_732_282), extension: "mp4")).ShouldBe([HealthFindingKind.TrailingData]);
    }

    [Theory]
    [InlineData("zero-blocks-xvid", true)]
    [InlineData("msmpeg4-harmless", false)]
    [InlineData("mp3-after-seek", false)]
    [InlineData("ogm-vorbis-episode", false)]
    [InlineData("concert-dv-p7", false)]
    [InlineData("h264-mkv", false)]
    [InlineData("xvid-clean", false)]
    public void Only_real_decoder_damage_counts_in_the_users_recorded_logs(string sample, bool damaged)
    {
        var (count, first) = DecodeLogPolicy.Count(Sample(sample));
        (count > 0).ShouldBe(damaged);
        if (damaged)
        {
            first.ShouldNotBeNull().ShouldNotContain(" @ 0");
        }
    }

    [Theory]
    [InlineData("[mpeg4 @ 0000027083122d80] ac-tex damaged at 12 10", true)]
    [InlineData("[h264 @ 000001] error while decoding MB 23 8, bytestream -5", true)]
    [InlineData("[hevc @ 000001] Invalid NAL unit size (1234 > 99).", true)]
    [InlineData("[vist#0:0/mpeg4 @ 01] [dec:mpeg4 @ 02] corrupt decoded frame", true)]
    [InlineData("[aist#0:1/mp3 @ 01] [dec:mp3float @ 02] Error submitting packet to decoder: Invalid data found when processing input", false)]
    [InlineData("[mp3float @ 01] Header missing", false)]
    [InlineData("[h264 @ 01] SEI type 5 size 817 truncated at 25", false)]
    [InlineData("[msmpeg4 @ 01] ext header missing, 16 left", false)]
    [InlineData("[mpeg4 @ 01] Discarding excessive bitstream in packed xvid", false)]
    [InlineData("[mpeg4 @ 01] Video uses a non-standard and wasteful way to store B-frames ('packed B-frames'). Consider using the mpeg4_unpack_bframes bitstream filter without encoding but stream copy to fix it.", false)]
    [InlineData("[null @ 01] Application provided invalid, non monotonically increasing dts to muxer in stream 2: 4 >= 4", false)]
    [InlineData("[h264 @ 01] reference picture missing during reorder", false)]
    [InlineData("[hevc @ 00000234fdb98440] Error constructing the frame RPS.", false)] // a seek into an open GOP (an HEVC episode)
    [InlineData("[hevc @ 0000029df63987c0] Skipping invalid undecodable NALU: 1", false)]
    [InlineData("[hevc @ 01] Invalid default display window", false)]
    [InlineData("[mpeg4 @ 01] illegal MB_type", true)]
    public void A_line_is_real_damage_or_a_known_harmless_message(string line, bool real) => DecodeLogPolicy.IsRealError(line).ShouldBe(real);

    [Fact]
    public void A_stored_first_message_now_known_harmless_is_recognised()
    {
        DecodeLogPolicy.IsKnownHarmless("[hevc] Error constructing the frame RPS.").ShouldBeTrue();
        DecodeLogPolicy.IsKnownHarmless("[mpeg4] ac-tex damaged at 12 10").ShouldBeFalse();
        DecodeLogPolicy.IsKnownHarmless(null).ShouldBeFalse();
    }

    [Fact]
    public void A_record_is_due_when_never_checked_changed_or_failed_and_keeps_the_users_ignores()
    {
        var record = FileHealthRecord.Start(MediaFileId.New(), MediaItemId.New());
        record.IsDue(100, Now, checkAll: false).ShouldBeTrue();
        record.Record([new HealthFinding(HealthFindingKind.WrongExtension, HealthSeverity.Note, Detail: "mkv"), new HealthFinding(HealthFindingKind.DualMono, HealthSeverity.Note)],
            100, Now, HealthCheckLevel.Quick, Now);
        (record.IsDue(100, Now, false), record.IsDue(101, Now, false), record.IsDue(100, Now.AddDays(1), false), record.IsDue(100, Now, true))
            .ShouldBe((false, true, true, true));
        record.Verdict.ShouldBe(HealthSeverity.Note);

        record.SetIgnored(HealthFindingKind.DualMono, true);
        record.Open.ShouldHaveSingleItem().Kind.ShouldBe(HealthFindingKind.WrongExtension);
        record.ExtensionChanged(Now);
        (record.Open.Count, record.Verdict).ShouldBe((0, (HealthSeverity?)null));
        record.Record([new HealthFinding(HealthFindingKind.DualMono, HealthSeverity.Note)], 100, Now, HealthCheckLevel.Quick, Now);
        record.Open.ShouldBeEmpty(); // the ignore stays across checks
        record.SetIgnored(HealthFindingKind.DualMono, false);
        record.Open.Count.ShouldBe(1);

        record.RecordFailure("ffprobe crashed", Now);
        record.IsDue(100, Now, false).ShouldBeTrue();
    }
}
