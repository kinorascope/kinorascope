using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Transcoding;
using Shouldly;
using Xunit;

namespace Kinorascope.Domain.Tests.Transcoding;

/// <summary>The checklist of a film's encode in <em>Encode details</em>: every step, what it does not need, what was thrown away.</summary>
public sealed class EncodeChecklistTests
{
    private static readonly VideoTiming Film = new(24, 1, true, 0, 0);
    private static readonly DateTime Start = new(2026, 11, 23, 19, 37, 20, DateTimeKind.Utc);

    private static TranscodePlan Plan(HdrFormat hdr = HdrFormat.Sdr, int? dolbyVision = null, bool subtitles = true, TranscodeSettings? settings = null)
    {
        var video = new VideoStreamInfo("hevc", null, 3840, 2160, 24, hdr == HdrFormat.Sdr ? 8 : 10, null, null, null, hdr, dolbyVision, dolbyVision is null ? null : 6, "16:9",
            "progressive", null);
        var tracks = new List<SourceTrack> { new(1, TrackKind.Audio, "truehd", "Dolby TrueHD + Dolby Atmos", 8, null, "eng", null, true, false, null) };
        if (subtitles)
        {
            tracks.Add(new(2, TrackKind.Subtitle, "hdmv_pgs_subtitle", null, 0, null, "eng", null, true, false, null));
        }

        var source = new TranscodeSource(@"D:\Concerts\Night Orchestra (2017)\Night Orchestra (2017).mkv", 83_000_000_000, TimeSpan.FromSeconds(8308), "matroska,webm", 0, video,
            199_392, null, null, tracks, 0, 0, 12, Film);
        return TranscodePlanner.Plan(source, settings ?? TranscodeSettings.Default, new HdrCapabilities(true, true, true)).Value;
    }

    private static EncodeStepRow Row(EncodeChecklist checklist, EncodeStep step) => checklist.Rows.Single(row => row.Step == step);

    [Fact]
    public void A_dolby_vision_film_in_parts_lists_every_step_and_skips_what_it_does_not_need()
    {
        var plan = Plan(HdrFormat.DolbyVision, dolbyVision: 7);
        plan.Hdr.Mode.ShouldBe(HdrMode.ConvertDolbyVisionProfile7);

        var rows = EncodeChecklist.Planned(plan);

        rows.Select(row => row.Step).ShouldBe(
        [
            EncodeStep.ReadHdr10Plus, EncodeStep.ReadDolbyVision, EncodeStep.ReadSource, EncodeStep.Audio, EncodeStep.Subtitles, EncodeStep.VideoInParts, EncodeStep.JoinParts,
            EncodeStep.AddDolbyVision, EncodeStep.PutTogether, EncodeStep.VerifyStreams, EncodeStep.VerifyAudio, EncodeStep.VerifyDecode, EncodeStep.VerifyPictures,
            EncodeStep.VerifyVmaf,
        ]); // no GoPro telemetry for a film
        rows[0].ShouldBe(new EncodeStepRow(EncodeStep.ReadHdr10Plus, EncodeStepState.Skipped) { Skip = EncodeSkipReason.NotNeeded });
        rows.Single(row => row.Step == EncodeStep.Audio).Count.ShouldBe(1);
        rows.Single(row => row.Step == EncodeStep.Subtitles).Count.ShouldBe(1);
        rows.Single(row => row.Step == EncodeStep.VerifyVmaf).ShouldBe(new EncodeStepRow(EncodeStep.VerifyVmaf, EncodeStepState.Skipped) { Skip = EncodeSkipReason.NotForHdr });
        rows.Where(row => row.Step != EncodeStep.ReadHdr10Plus && row.Step != EncodeStep.VerifyVmaf).ShouldAllBe(row => row.State == EncodeStepState.Waiting);
    }

    [Fact]
    public void An_sdr_film_without_subtitles_in_two_passes_skips_dolby_vision_the_subtitles_and_the_join()
    {
        var rows = EncodeChecklist.Planned(Plan(subtitles: false, settings: TranscodeSettings.Default with { RateControl = RateControlMode.Bitrate, VideoBitrateKbps = 6000 }));

        rows.Select(row => row.Step).ShouldContain(EncodeStep.VideoPass1);
        rows.Select(row => row.Step).ShouldContain(EncodeStep.VideoPass2);
        rows.Select(row => row.Step).ShouldNotContain(EncodeStep.VideoInParts);
        rows.Single(row => row.Step == EncodeStep.ReadDolbyVision).Skip.ShouldBe(EncodeSkipReason.NotNeeded);
        rows.Single(row => row.Step == EncodeStep.AddDolbyVision).State.ShouldBe(EncodeStepState.Skipped);
        rows.Single(row => row.Step == EncodeStep.Subtitles).ShouldBe(new EncodeStepRow(EncodeStep.Subtitles, EncodeStepState.Skipped) { Skip = EncodeSkipReason.NoTrack });
        rows.Single(row => row.Step == EncodeStep.JoinParts).Skip.ShouldBe(EncodeSkipReason.OnePiece);
        rows.Single(row => row.Step == EncodeStep.VerifyVmaf).State.ShouldBe(EncodeStepState.Waiting);
        EncodeChecklist.Planned(Plan(settings: TranscodeSettings.Default with { VerifyWithVmaf = false }))
            .Single(row => row.Step == EncodeStep.VerifyVmaf).Skip.ShouldBe(EncodeSkipReason.TurnedOff);
    }

    [Fact]
    public void A_film_the_user_sends_again_in_one_piece_is_never_cut_into_parts()
    {
        var plan = Plan(settings: TranscodeSettings.Default with { InOnePiece = true });

        PartPolicy.OnePieceReason(plan).ShouldNotBeNull().ShouldContain("you chose");
        var rows = EncodeChecklist.Planned(plan);
        rows.Select(row => row.Step).ShouldContain(EncodeStep.VideoInOnePiece);
        rows.Select(row => row.Step).ShouldNotContain(EncodeStep.VideoInParts);
        rows.Single(row => row.Step == EncodeStep.JoinParts).Skip.ShouldBe(EncodeSkipReason.OnePiece);
    }

    [Fact]
    public void Parts_thrown_away_are_discarded_with_the_reason_and_the_video_runs_again_in_one_piece()
    {
        // The concert of 2026-11-23/24: 27 parts in 12:43 h, the joined video 8 ms off — the parts deleted, the film again in one piece.
        var checklist = EncodeChecklist.Start(Start);
        checklist.Plan(Plan(HdrFormat.DolbyVision, dolbyVision: 7), Start.AddSeconds(1));
        checklist.Apply(EncodeStep.ReadDolbyVision, EncodeStepState.Running, Start.AddSeconds(1));
        checklist.Apply(EncodeStep.ReadSource, EncodeStepState.Running, Start.AddMinutes(13));
        checklist.Apply(EncodeStep.Audio, EncodeStepState.Running, Start.AddMinutes(26));
        checklist.Apply(EncodeStep.Subtitles, EncodeStepState.Running, Start.AddMinutes(40));
        checklist.Apply(EncodeStep.VideoInParts, EncodeStepState.Running, Start.AddMinutes(53), count: 27);
        checklist.Apply(EncodeStep.VideoInParts, EncodeStepState.Running, Start.AddHours(5)); // progress only
        var joined = Start.AddMinutes(53).AddHours(12).AddMinutes(43);
        checklist.Apply(EncodeStep.JoinParts, EncodeStepState.Running, joined);
        const string Reason = "The joined video differs from the source: video frame 6,145 is at 256.042 s instead of 256.050 s";
        checklist.Apply(EncodeStep.VideoAgainInOnePiece, EncodeStepState.Running, joined.AddSeconds(16), note: Reason, discardedBecause: true);

        Row(checklist, EncodeStep.ReadDolbyVision).ShouldBe(new EncodeStepRow(EncodeStep.ReadDolbyVision, EncodeStepState.Done) { StartedUtc = Start.AddSeconds(1), Took = TimeSpan.FromMinutes(13) - TimeSpan.FromSeconds(1) });
        Row(checklist, EncodeStep.VideoInParts).ShouldBe(new EncodeStepRow(EncodeStep.VideoInParts, EncodeStepState.Discarded)
        {
            StartedUtc = Start.AddMinutes(53),
            Took = new TimeSpan(12, 43, 0),
            Count = 27,
        });
        Row(checklist, EncodeStep.JoinParts).State.ShouldBe(EncodeStepState.Discarded);
        Row(checklist, EncodeStep.JoinParts).Took.ShouldBe(TimeSpan.FromSeconds(16));
        Row(checklist, EncodeStep.JoinParts).Note.ShouldBe(Reason);
        var steps = checklist.Rows.Select(row => row.Step).ToList();
        steps.IndexOf(EncodeStep.VideoAgainInOnePiece).ShouldBe(steps.IndexOf(EncodeStep.JoinParts) + 1);
        Row(checklist, EncodeStep.VideoAgainInOnePiece).State.ShouldBe(EncodeStepState.Running);
        checklist.Rows.Count(row => row.State == EncodeStepState.Running).ShouldBe(1);

        // Then Dolby Vision, the file, the checks — and the end: every step done, VMAF still skipped for HDR.
        foreach (var step in new[] { EncodeStep.AddDolbyVision, EncodeStep.PutTogether, EncodeStep.VerifyStreams, EncodeStep.VerifyAudio, EncodeStep.VerifyDecode, EncodeStep.VerifyPictures })
        {
            checklist.Apply(step, EncodeStepState.Running, joined.AddHours(13));
        }

        checklist.Finish(EncodeStepState.Done, joined.AddHours(14));
        checklist.Rows.Where(row => row.Step is not (EncodeStep.ReadHdr10Plus or EncodeStep.VerifyVmaf or EncodeStep.VideoInParts or EncodeStep.JoinParts))
            .ShouldAllBe(row => row.State == EncodeStepState.Done);
        Row(checklist, EncodeStep.VerifyVmaf).Skip.ShouldBe(EncodeSkipReason.NotForHdr);
        Row(checklist, EncodeStep.VerifyPictures).Took.ShouldBe(TimeSpan.FromHours(1));
    }

    [Fact]
    public void A_video_planned_in_parts_that_runs_in_one_piece_takes_their_place_and_the_join_is_skipped()
    {
        // A source without a time on every packet (an AVI with B-frames) is never cut, whatever the plan expected.
        var checklist = EncodeChecklist.Start(Start);
        checklist.Plan(Plan(), Start);
        checklist.Apply(EncodeStep.ReadSource, EncodeStepState.Running, Start);
        checklist.Apply(EncodeStep.Audio, EncodeStepState.Running, Start.AddMinutes(1));
        checklist.Apply(EncodeStep.Subtitles, EncodeStepState.Running, Start.AddMinutes(2));
        checklist.Apply(EncodeStep.VideoInOnePiece, EncodeStepState.Running, Start.AddMinutes(3));

        var steps = checklist.Rows.Select(row => row.Step).ToList();
        steps.ShouldNotContain(EncodeStep.VideoInParts);
        steps.IndexOf(EncodeStep.VideoInOnePiece).ShouldBe(steps.IndexOf(EncodeStep.Subtitles) + 1);
        Row(checklist, EncodeStep.JoinParts).ShouldBe(new EncodeStepRow(EncodeStep.JoinParts, EncodeStepState.Skipped) { Skip = EncodeSkipReason.OnePiece });
        Row(checklist, EncodeStep.Subtitles).Took.ShouldBe(TimeSpan.FromMinutes(1));
    }

    [Fact]
    public void Steps_kept_from_an_earlier_attempt_say_so_and_a_stop_leaves_the_rest_waiting()
    {
        var checklist = EncodeChecklist.Start(Start);
        checklist.Plan(Plan(), Start.AddSeconds(2));
        checklist.Apply(EncodeStep.ReadSource, EncodeStepState.Kept, Start.AddSeconds(2));
        checklist.Apply(EncodeStep.Audio, EncodeStepState.Kept, Start.AddSeconds(2));
        checklist.Apply(EncodeStep.Subtitles, EncodeStepState.Kept, Start.AddSeconds(2));
        checklist.Apply(EncodeStep.VideoInParts, EncodeStepState.Running, Start.AddSeconds(3), count: 27);

        checklist.Finish(EncodeStepState.Stopped, Start.AddHours(2));

        Row(checklist, EncodeStep.Prepare).ShouldBe(new EncodeStepRow(EncodeStep.Prepare, EncodeStepState.Done) { StartedUtc = Start, Took = TimeSpan.FromSeconds(2) });
        Row(checklist, EncodeStep.ReadSource).State.ShouldBe(EncodeStepState.Kept);
        Row(checklist, EncodeStep.Subtitles).State.ShouldBe(EncodeStepState.Kept);
        Row(checklist, EncodeStep.VideoInParts).State.ShouldBe(EncodeStepState.Stopped);
        Row(checklist, EncodeStep.VideoInParts).Took.ShouldBe(TimeSpan.FromHours(2) - TimeSpan.FromSeconds(3));
        Row(checklist, EncodeStep.JoinParts).State.ShouldBe(EncodeStepState.Waiting);
        Row(checklist, EncodeStep.VerifyDecode).State.ShouldBe(EncodeStepState.Waiting);
    }

    [Fact]
    public void A_failed_check_fails_its_step_and_vmaf_after_it_is_skipped_with_the_reason()
    {
        var checklist = EncodeChecklist.Start(Start);
        checklist.Plan(Plan(), Start);
        checklist.Apply(EncodeStep.VerifyPictures, EncodeStepState.Running, Start.AddHours(3));
        checklist.Apply(EncodeStep.VerifyPictures, EncodeStepState.Failed, Start.AddHours(4), note: "pictures differ from 0:41:10 to 0:46:30");
        checklist.Apply(EncodeStep.VerifyVmaf, EncodeStepState.Skipped, Start.AddHours(4), EncodeSkipReason.PicturesDiffer);

        checklist.Finish(EncodeStepState.Failed, Start.AddHours(4), "pictures differ from 0:41:10 to 0:46:30");

        Row(checklist, EncodeStep.VerifyPictures).ShouldBe(new EncodeStepRow(EncodeStep.VerifyPictures, EncodeStepState.Failed)
        {
            StartedUtc = Start.AddHours(3),
            Took = TimeSpan.FromHours(1),
            Note = "pictures differ from 0:41:10 to 0:46:30",
        });
        Row(checklist, EncodeStep.VerifyVmaf).Skip.ShouldBe(EncodeSkipReason.PicturesDiffer);
        checklist.Rows.Count(row => row.State == EncodeStepState.Failed).ShouldBe(1);
    }

    [Fact]
    public void A_failure_fails_the_step_that_ran_and_a_film_that_could_not_be_planned_fails_its_preparation()
    {
        var checklist = EncodeChecklist.Start(Start);
        checklist.Plan(Plan(), Start);
        checklist.Apply(EncodeStep.PutTogether, EncodeStepState.Running, Start.AddHours(1));
        checklist.Finish(EncodeStepState.Failed, Start.AddHours(1).AddMinutes(2), "mkvmerge failed (exit code 2)");
        Row(checklist, EncodeStep.PutTogether).ShouldBe(new EncodeStepRow(EncodeStep.PutTogether, EncodeStepState.Failed)
        {
            StartedUtc = Start.AddHours(1),
            Took = TimeSpan.FromMinutes(2),
            Note = "mkvmerge failed (exit code 2)",
        });
        Row(checklist, EncodeStep.VerifyStreams).State.ShouldBe(EncodeStepState.Waiting);

        var unplanned = EncodeChecklist.Start(Start);
        unplanned.Finish(EncodeStepState.Failed, Start.AddSeconds(4), "The source could not be read.");
        unplanned.Rows.ShouldBe([new EncodeStepRow(EncodeStep.Prepare, EncodeStepState.Failed) { StartedUtc = Start, Took = TimeSpan.FromSeconds(4), Note = "The source could not be read." }]);
    }
}
