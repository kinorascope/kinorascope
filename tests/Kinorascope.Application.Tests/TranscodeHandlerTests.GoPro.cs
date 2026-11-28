using Microsoft.Extensions.DependencyInjection;
using Kinorascope.Application.Transcoding;
using Kinorascope.Domain.Transcoding;
using Shouldly;
using Xunit;

namespace Kinorascope.Application.Tests;

/// <summary>
/// GoPro clips apart from the films: a folder queues only its GoPro clips with the GoPro settings, a
/// short clip is analysed whole with AV1 in the GoPro range, the next clip of the trip starts at the median of the trip's answers that
/// reached the target, a clip that does not pay off gets its video copied, and what is learned is learned per kind.
/// </summary>
public sealed partial class TranscodeHandlerTests
{
    private string Clip(string root, string folder, string name)
    {
        var path = Path.Combine(root, folder, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[10]);
        return path;
    }

    [Fact]
    public async Task A_gopro_folder_queues_only_its_gopro_clips_with_the_gopro_settings_and_skips_the_ones_done()
    {
        var root = Path.Combine(_temp, "GoPro");
        var coast = Clip(root, "2026-03-14 Coast", "GX010152.MP4");
        Clip(root, "2026-03-14 Coast", "GX010153.MP4");
        Clip(root, "2026-03-14 Coast", "home.mp4"); // not a GoPro clip
        Clip(root, "2024-01-01 City", "GX010007.mkv"); // an earlier encode — not an MP4, never probed
        Clip(root, "2026-03-13 Lakes", "GX010141.MP4");
        var encoded = Path.Combine(_temp, "Encodes", "2026-03-13 Lakes", "GX010141 [AV1].mkv");
        Directory.CreateDirectory(Path.GetDirectoryName(encoded)!);
        await File.WriteAllBytesAsync(encoded, new byte[10], Ct);

        var result = await Handler<AddGoProFolderHandler>().HandleAsync(new AddGoProFolderCommand(root), Ct);

        result.Value.Added.Count.ShouldBe(2);
        (result.Value.NotGoPro, result.Value.AlreadyDone, result.Value.Problems.Count).ShouldBe((1, 1, 0));
        var entry = _entries.Entries.Single(e => e.SourcePath == coast);
        entry.Kind.ShouldBe(EncodeSourceKind.GoPro);
        entry.Title.ShouldBe("2026-03-14 Coast · GX010152");
        entry.OutputPath.ShouldBe(Path.Combine(_temp, "Encodes", "2026-03-14 Coast", "GX010152 [AV1].mkv"));
        (entry.Settings.Encoder, entry.Settings.Quality, entry.Settings.Preset, entry.Settings.Audio, entry.Settings.Goal)
            .ShouldBe((VideoEncoder.SvtAv1, 48.0, X265Preset.Slow, AudioHandling.KeepAll, TranscodeGoal.QualityTarget));
        entry.SourceSummary.ShouldStartWith("GoPro HERO11 Black · ");
        entry.SourceSummary.ShouldContain("· 0:25 ·");
        entry.Notes.ShouldContain(note => note.Contains("folder's day (2026-03-14)", StringComparison.Ordinal));

        // The folder of all trips again (after a new trip): what is queued is only counted.
        var again = await Handler<AddGoProFolderHandler>().HandleAsync(new AddGoProFolderCommand(root), Ct);
        again.Value.Added.ShouldBeEmpty();
        (again.Value.NotGoPro, again.Value.AlreadyDone, again.Value.Problems.Count).ShouldBe((1, 3, 0));

        (await Handler<AddGoProFolderHandler>().HandleAsync(new AddGoProFolderCommand(Path.Combine(_temp, "nowhere")), Ct)).Error!.Code.ShouldBe("Transcode.FolderMissing");
    }

    [Fact]
    public async Task A_short_gopro_clip_is_measured_whole_with_av1_in_the_gopro_range_and_the_next_clip_of_the_trip_starts_at_its_answer()
    {
        var root = Path.Combine(_temp, "GoPro");
        Clip(root, "2026-03-14 Coast", "GX010152.MP4");
        Clip(root, "2026-03-14 Coast", "GX010153.MP4");
        await Handler<AddGoProFolderHandler>().HandleAsync(new AddGoProFolderCommand(root), Ct);
        var (first, second) = (_entries.Entries[0], _entries.Entries[1]);
        var runner = _services.GetRequiredService<TranscodeSuggestRunner>();

        // The fake reaches VMAF 81 at AV1 ≈ 59.9 — above the films' AV1 range (55).
        runner.Enqueue([new SuggestRequest(first.Id, first.Title, null, 81, false)]);
        await WaitUntilAsync(() => !runner.Snapshot.IsRunning);

        var suggestion = first.Suggestion.ShouldNotBeNull();
        suggestion.WholeSource.ShouldBeTrue();
        suggestion.TriedEncoders.ShouldBe([VideoEncoder.SvtAv1]);
        // Aimed on the curve: one probe fewer than the films' straight line (48, 53, 58, 59, 60).
        suggestion.Results.Select(result => result.Probe.Crf).ShouldBe([48, 51, 59, 60]);
        suggestion.Best.Crf.ShouldBe(59);
        suggestion.Rules!.Aims.ShouldBeEmpty();
        _segments.Samples.ShouldAllBe(sample => sample.Start == TimeSpan.Zero && sample.Length == TimeSpan.FromSeconds(25));

        // The next clip of the same trip starts at the trip's answer, its first step 2 (the films' AV1 step of 5 overshot).
        runner.Enqueue([new SuggestRequest(second.Id, second.Title, null, 81, false)]);
        await WaitUntilAsync(() => !runner.Snapshot.IsRunning);
        second.Suggestion.ShouldNotBeNull().Results.Select(result => result.Probe.Crf).ShouldBe([59, 61, 60]);

        // A clip longer than a minute is sampled like a film.
        _probe.ClipLength = TimeSpan.FromMinutes(8);
        var longer = Clip(root, "2026-03-16 Harbour", "GX010170.MP4");
        await Handler<AddGoProFolderHandler>().HandleAsync(new AddGoProFolderCommand(root), Ct);
        var entry = _entries.Entries.Single(e => e.SourcePath == longer);
        var sampled = (await Handler<AnalyseAndSuggestHandler>().HandleAsync(
            new AnalyseAndSuggestCommand(UpdateTranscodeEntryHandler.SourceOf(entry), entry.Settings, false, 81, entry.Id.ToString()), null, Ct)).Value;
        sampled.WholeSource.ShouldBeFalse();
        _segments.Samples.TakeLast(4).ShouldAllBe(sample => sample.Length == TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task A_clip_that_does_not_pay_off_gets_its_video_copied_and_the_trip_starts_only_from_answers_that_reached_the_target()
    {
        // four clips of a trip (water) did not pay off — their video only needed repackaging into an MKV; the clip after one of them started at
        // its answer and measured three files bigger than the original.
        var root = Path.Combine(_temp, "GoPro");
        Clip(root, "2026-03-13 Lakes", "GX010138.MP4");
        Clip(root, "2026-03-13 Lakes", "GX010139.MP4");
        Clip(root, "2026-03-13 Lakes", "GX010140.MP4");
        await Handler<AddGoProFolderHandler>().HandleAsync(new AddGoProFolderCommand(root), Ct);
        var (calm, water, next) = (_entries.Entries[0], _entries.Entries[1], _entries.Entries[2]);
        var runner = _services.GetRequiredService<TranscodeSuggestRunner>();
        runner.Enqueue([new SuggestRequest(calm.Id, calm.Title, null, 81, false)]);
        await WaitUntilAsync(() => !runner.Snapshot.IsRunning);
        calm.Suggestion.ShouldNotBeNull().Best.Crf.ShouldBe(59);

        // Water: every CRF that reaches the target is too big for the saving — the suggestion copies the video.
        _segments.Av1SizeFactor = 200;
        runner.Enqueue([new SuggestRequest(water.Id, water.Title, null, 81, false)]);
        await WaitUntilAsync(() => !runner.Snapshot.IsRunning);
        var copy = water.Suggestion.ShouldNotBeNull();
        (copy.CopyVideo, copy.ReachedTarget, copy.IsRecommended, copy.CanAccept).ShouldBe((true, false, true, true));

        var accepted = await Handler<AcceptSuggestionsHandler>().HandleAsync(new AcceptSuggestionsCommand([water.Id], "Accept all"), Ct);
        accepted.Accepted.ShouldBe([water.Id]);
        water.Settings.CopyVideo.ShouldBeTrue();
        water.SuggestionStatus.ShouldBe(SuggestionStatus.Accepted);
        water.OutputPath.ShouldBe(Path.Combine(_temp, "Encodes", "2026-03-13 Lakes", "GX010139.mkv"));

        // The next clip starts at the trip's answers that reached the target (59), not at what the water's search ended with.
        _segments.Av1SizeFactor = 0.8;
        runner.Enqueue([new SuggestRequest(next.Id, next.Title, null, 81, false)]);
        await WaitUntilAsync(() => !runner.Snapshot.IsRunning);
        next.Suggestion.ShouldNotBeNull().Results[0].Probe.Crf.ShouldBe(59);
        next.Suggestion.CopyVideo.ShouldBeFalse();

        // Re-encoded after all: the suffix comes back.
        var update = await Handler<UpdateTranscodeEntryHandler>().HandleAsync(new UpdateTranscodeEntryCommand(water.Id, water.Settings with { CopyVideo = false }), Ct);
        update.IsSuccess.ShouldBeTrue();
        water.OutputPath.ShouldBe(Path.Combine(_temp, "Encodes", "2026-03-13 Lakes", "GX010139 [AV1].mkv"));
    }

    [Fact]
    public async Task Films_and_gopro_clips_learn_apart_and_a_clip_measured_whole_never_calibrates_the_aim()
    {
        var rules = new SuggestRules(95, 3, 2, 2, SuggestChoice.Balanced);
        for (var i = 0; i < 6; i++)
        {
            _entries.Add(FinishedEncode($"Film {i}", 96.8 - 0.4, i < 3 ? rules : null));
            _entries.Add(FinishedEncode($"GX01020{i}", 96.8, rules, EncodeSourceKind.GoPro, wholeSource: i < 4));
        }

        var films = await Handler<GetSuggestionTuningHandler>().HandleAsync(Ct);
        films.VerifiedEncodes.ShouldBe(6);
        films.Aims.Single(aim => aim.Encoder == VideoEncoder.X265).ShouldBe(new EncoderAim(VideoEncoder.X265, 0.4, 6));
        films.Choices.ShouldBe(3);

        // Of the six GoPro encodes four were measured whole: two calibrate (too few for an aim); all six were choices.
        var clips = await Handler<GetSuggestionTuningHandler>().HandleAsync(EncodeSourceKind.GoPro, Ct);
        clips.VerifiedEncodes.ShouldBe(2);
        clips.Choices.ShouldBe(6);

        // A clip measured whole aims at the target itself.
        films.RulesFor(95, new Settings.EncodeSettings(), wholeSource: true).AimFor(VideoEncoder.X265).ShouldBe(95);
    }
}
