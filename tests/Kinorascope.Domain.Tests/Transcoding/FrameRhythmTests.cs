using Kinorascope.Domain.Transcoding;
using Shouldly;
using Xunit;

namespace Kinorascope.Domain.Tests.Transcoding;

/// <summary>How a source's frames follow their frame rate, and the frame-time comparison's words for the log (2026-11-24).</summary>
public sealed class FrameRhythmTests
{
    [Fact]
    public void A_film_at_23_976_fps_stored_in_milliseconds_is_on_its_rhythm()
    {
        // Matroska rounds every time to the millisecond: half a millisecond is the container, not the film.
        const double Fps = 24000 / 1001.0;
        var times = Enumerable.Range(0, 5000).Select(i => Math.Round(i / Fps * 1000) / 1000).ToList();

        var rhythm = EncodeStagePolicy.Rhythm(times, Fps).ShouldNotBeNull();

        rhythm.OnRhythm.ShouldBeTrue();
        rhythm.Note().ShouldBeNull();
        rhythm.Describe(Fps).ShouldBe("every one of the 5,000 frames on the regular rhythm of 23.976 fps (within 1 ms)");
    }

    [Fact]
    public void A_disc_joined_from_two_pieces_is_off_its_rhythm_from_the_join()
    {
        // The concert film: from frame 72 every frame 8 ms after n / 24.
        var times = Enumerable.Range(0, 288).Select(i => Math.Round((i * 1000 / 24.0) + (i >= 72 ? 8 : 0)) / 1000).ToList();

        var rhythm = EncodeStagePolicy.Rhythm(times, 24).ShouldNotBeNull();

        (rhythm.OffFrames, rhythm.FirstOffFrame).ShouldBe((216, 72));
        rhythm.FirstOffMilliseconds.ShouldBe(8, 0.5);
        rhythm.Note().ShouldBe("216 frames off the regular rhythm (from frame 72, +8 ms) — their own times are kept");
        EncodeStagePolicy.Rhythm([], 24).ShouldBeNull();
        EncodeStagePolicy.Rhythm(times, 0).ShouldBeNull();
    }

    [Fact]
    public void The_frame_time_check_names_the_worst_frame_and_how_many_are_off()
    {
        var source = Enumerable.Range(0, 288).Select(i => Math.Round((i * 1000 / 24.0) + (i >= 72 ? 8 : 0)) / 1000).ToList();
        var onGrid = Enumerable.Range(0, 288).Select(i => Math.Round(i * 1000 / 24.0) / 1000).ToList();

        var same = EncodeStagePolicy.CompareTimeline(source, source);
        same.Describe().ShouldBe("288 frames, each at the source's time (largest difference 0 ms)");

        var rounded = EncodeStagePolicy.CompareTimeline(source, onGrid);
        rounded.Passed.ShouldBeFalse();
        (rounded.WorstFrame >= 72, rounded.FramesOffByMoreThanMillisecond).ShouldBe((true, 216));
        rounded.Describe().ShouldContain("216 of 288 frames more than 1 ms from the source's time, the largest 8");
    }

    [Fact]
    public void A_step_keeps_what_it_measured_as_its_note()
    {
        var checklist = EncodeChecklist.Start(DateTime.UnixEpoch);
        checklist.Apply(EncodeStep.ReadSource, EncodeStepState.Running, DateTime.UnixEpoch);
        checklist.Apply(EncodeStep.ReadSource, EncodeStepState.Running, DateTime.UnixEpoch.AddMinutes(1), note: "216 frames off the regular rhythm");
        checklist.Apply(EncodeStep.Audio, EncodeStepState.Kept, DateTime.UnixEpoch.AddMinutes(2), note: "kept");

        var source = checklist.Rows.Single(row => row.Step == EncodeStep.ReadSource);
        (source.State, source.Note, source.StartedUtc).ShouldBe((EncodeStepState.Done, "216 frames off the regular rhythm", DateTime.UnixEpoch));
        checklist.Rows.Single(row => row.Step == EncodeStep.Audio).Note.ShouldBe("kept");
    }
}
