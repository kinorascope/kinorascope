using Kinorascope.Domain.Common;
using Kinorascope.Domain.Transcoding;
using Shouldly;
using Xunit;

namespace Kinorascope.Domain.Tests.Transcoding;

/// <summary>Which waiting entries a run of the encode queue takes.</summary>
public sealed class QueueTakePolicyTests
{
    private static readonly DateTime Now = new(2026, 11, 16, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void An_accepted_entry_is_encoded_and_one_still_being_analysed_never_starts_before_its_analysis_ended()
    {
        var accepted = Entry();
        accepted.RecordSuggestion(SuggestionPolicyTests.Suggestion(accepted.Settings) with { SizeLimitBytes = 4_800_000_000 }, Now);
        accepted.ChangeSettings(SuggestionPolicy.Apply(accepted.Settings, accepted.Suggestion!), accepted.OutputPath, [], Now);
        accepted.SuggestionStatus.ShouldBe(SuggestionStatus.Accepted);

        foreach (var way in Enum.GetValues<UnacceptedEntries>())
        {
            QueueTakePolicy.Decide(accepted, false, way).ShouldBe(QueueTake.Encode);
            QueueTakePolicy.Decide(accepted, true, way).ShouldBe(QueueTake.WaitForAnalysis);
            QueueTakePolicy.Decide(Entry(), true, way).ShouldBe(QueueTake.WaitForAnalysis);
        }
    }

    [Fact]
    public void A_ready_suggestion_is_accepted_by_the_queue_only_when_the_user_chose_so_and_only_one_accept_all_would_take()
    {
        var ready = Entry();
        ready.RecordSuggestion(SuggestionPolicyTests.Suggestion(ready.Settings) with { SizeLimitBytes = 4_800_000_000 }, Now);
        ready.Suggestion!.IsRecommended.ShouldBeTrue();
        QueueTakePolicy.Decide(ready, false, UnacceptedEntries.AcceptWhenReady).ShouldBe(QueueTake.AcceptAndEncode);
        QueueTakePolicy.Decide(ready, false, UnacceptedEntries.OnlyAccepted).ShouldBe(QueueTake.Skip);
        QueueTakePolicy.Decide(ready, false, UnacceptedEntries.All).ShouldBe(QueueTake.Encode);

        // Misses the target (the best quality that still fits): the user decides — never accepted by the queue.
        var missed = Entry();
        missed.RecordSuggestion(SuggestionPolicyTests.Suggestion(missed.Settings) with { SizeLimitBytes = 4_800_000_000, ReachedTarget = false }, Now);
        missed.Suggestion!.CanAccept.ShouldBeTrue();
        QueueTakePolicy.Decide(missed, false, UnacceptedEntries.AcceptWhenReady).ShouldBe(QueueTake.Skip);

        // Does not pay off at all.
        var tooBig = Entry();
        tooBig.RecordSuggestion(SuggestionPolicyTests.Suggestion(tooBig.Settings, expectedBytes: 5_500_000_000) with { SizeLimitBytes = 4_800_000_000 }, Now);
        QueueTakePolicy.Decide(tooBig, false, UnacceptedEntries.AcceptWhenReady).ShouldBe(QueueTake.Skip);
        QueueTakePolicy.Decide(tooBig, false, UnacceptedEntries.All).ShouldBe(QueueTake.Encode);
    }

    [Fact]
    public void An_entry_never_analysed_waits_but_settings_changed_after_the_analysis_and_an_entry_started_before_are_the_users()
    {
        var never = Entry();
        QueueTakePolicy.Decide(never, false, UnacceptedEntries.AcceptWhenReady).ShouldBe(QueueTake.Skip);
        QueueTakePolicy.Decide(never, false, UnacceptedEntries.OnlyAccepted).ShouldBe(QueueTake.Skip);
        QueueTakePolicy.Decide(never, false, UnacceptedEntries.All).ShouldBe(QueueTake.Encode);

        // : the preset changed after the analysis — a real choice.
        var changed = Entry();
        changed.RecordSuggestion(SuggestionPolicyTests.Suggestion(changed.Settings), Now);
        changed.ChangeSettings(changed.Settings with { Preset = X265Preset.Medium }, changed.OutputPath, [], Now);
        changed.SuggestionStatus.ShouldBe(SuggestionStatus.Outdated);
        QueueTakePolicy.Decide(changed, false, UnacceptedEntries.OnlyAccepted).ShouldBe(QueueTake.Encode);

        // Interrupted while encoding (its parts are kept): it goes on with its settings.
        var interrupted = Entry();
        interrupted.Start("log", Now);
        interrupted.Requeue(interrupted.Position, Now);
        QueueTakePolicy.Decide(interrupted, false, UnacceptedEntries.OnlyAccepted).ShouldBe(QueueTake.Encode);

        // Only waiting entries are taken.
        interrupted.Start("log", Now);
        QueueTakePolicy.Decide(interrupted, false, UnacceptedEntries.All).ShouldBe(QueueTake.Skip);
        QueueTakePolicy.IsTaken(QueueTake.Skip).ShouldBeFalse();
        QueueTakePolicy.IsTaken(QueueTake.WaitForAnalysis).ShouldBeTrue();
    }

    [Fact]
    public void A_gopro_clip_whose_video_does_not_pay_off_is_copied_when_the_queue_accepts_its_suggestion()
    {
        var clip = Entry();
        clip.RecordSuggestion(SuggestionPolicyTests.Suggestion(clip.Settings, expectedBytes: 5_500_000_000) with { SizeLimitBytes = 4_800_000_000, CopyVideo = true }, Now);
        (clip.Suggestion!.IsRecommended, clip.Suggestion.CanAccept).ShouldBe((true, true));
        QueueTakePolicy.Decide(clip, false, UnacceptedEntries.AcceptWhenReady).ShouldBe(QueueTake.AcceptAndEncode);
    }

    private static TranscodeEntry Entry() =>
        TranscodeEntry.Queue(MediaItemId.New(), "Bramblewood (2015)", @"D:\Movies HD\Bramblewood (2015)\Bramblewood (2015).mkv", 6_000_000_000, Now, "720p H.264",
            TranscodeSettings.Default with { Quality = 20 }, @"G:\Encodes\Bramblewood (2015) [x265].mkv", [], 1, Now).Value;
}
