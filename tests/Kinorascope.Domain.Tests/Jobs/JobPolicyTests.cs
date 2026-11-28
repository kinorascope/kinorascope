using Kinorascope.Domain.Analysis;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Common;
using Kinorascope.Domain.Jobs;
using Shouldly;
using Xunit;

namespace Kinorascope.Domain.Tests.Jobs;

public sealed class JobPolicyTests
{
    [Fact]
    public void Ai_selection_follows_frames_mode_force_prompt_version_and_suspicion()
    {
        var empty = QualityAnalysis.Start(MediaItemId.New(), 0, QualityScore.From(8.0), TestData.Now);
        AiSelectionPolicy.Decide(AiMode.AllItems, QualityScore.From(8.0), empty, "v1", true, false).Reason.ShouldBe(AiSelectionReason.NoFrames);
        AiSelectionPolicy.Decide(AiMode.AllItems, QualityScore.From(8.0), null, "v1", true, false).NeedsAi.ShouldBeFalse();

        var clean = Captured(QualityScore.From(8.0), TestData.Metrics(8.0));
        AiSelectionPolicy.Decide(AiMode.Off, QualityScore.From(8.0), clean, "v1", true, true).ShouldBe((false, AiSelectionReason.AiOff));
        AiSelectionPolicy.Decide(AiMode.AllItems, QualityScore.From(8.0), clean, "v1", true, false).ShouldBe((true, AiSelectionReason.AllItems));
        AiSelectionPolicy.Decide(AiMode.SuspectsOnly, QualityScore.From(8.0), clean, "v1", true, false).ShouldBe((false, AiSelectionReason.NotSuspect));
        AiSelectionPolicy.Decide(AiMode.SuspectsOnly, QualityScore.From(5.0), clean, "v1", true, false).ShouldBe((true, AiSelectionReason.Suspect));

        // Lifted blacks in every frame are a CAM signal even with a good technical score.
        var lifted = Captured(QualityScore.From(8.0), TestData.Metrics(6.5, lowestLuma: 40, range: 120));
        AiSelectionPolicy.Decide(AiMode.SuspectsOnly, QualityScore.From(8.0), lifted, "v1", true, false).ShouldBe((true, AiSelectionReason.Suspect));

        clean.RecordAiVerdict(TestData.Verdict(6.0, SourceType.DvdRip), TestData.Now);
        AiSelectionPolicy.Decide(AiMode.AllItems, QualityScore.From(8.0), clean, "v1", true, false).ShouldBe((false, AiSelectionReason.AlreadyAssessed));
        AiSelectionPolicy.Decide(AiMode.AllItems, QualityScore.From(8.0), clean, "v2", true, false).ShouldBe((true, AiSelectionReason.AllItems),
            "a new prompt version makes the old verdict stale");
        AiSelectionPolicy.Decide(AiMode.AllItems, QualityScore.From(8.0), clean, "v1", false, false).NeedsAi.ShouldBeTrue();
        AiSelectionPolicy.Decide(AiMode.AllItems, QualityScore.From(8.0), clean, "v1", true, true).ShouldBe((true, AiSelectionReason.Forced));
        AiSelectionPolicy.Decide(AiMode.SuspectsOnly, QualityScore.From(8.0), clean, "v1", true, true).ShouldBe((false, AiSelectionReason.NotSuspect),
            "force re-analysis does not override the library's AI mode");
    }

    [Fact]
    public void Finished_jobs_cannot_be_cancelled_and_cancelled_jobs_cannot_be_retried()
    {
        var job = AnalysisJob.Create("DivX", JobStages.All, JobOptions.Default, [(MediaItemId.New(), 1)], TestData.Now);
        job.Start(TestData.Now);
        job.FinishEntryWithOutcome(job.TakeNext(TestData.Now)!.Id, QueueEntryState.Failed, "bad json", TestData.Now);
        job.Status.ShouldBe(JobStatus.Completed);
        Should.Throw<DomainException>(() => job.Cancel(TestData.Now));

        var other = AnalysisJob.Create("HD", JobStages.All, JobOptions.Default, [(MediaItemId.New(), 1)], TestData.Now);
        other.Start(TestData.Now);
        other.FinishEntryWithOutcome(other.TakeNext(TestData.Now)!.Id, QueueEntryState.Failed, "x", TestData.Now);
        var third = AnalysisJob.Create("S", JobStages.All, JobOptions.Default, [(MediaItemId.New(), 1), (MediaItemId.New(), 1)], TestData.Now);
        third.Start(TestData.Now);
        third.FinishEntryWithOutcome(third.TakeNext(TestData.Now)!.Id, QueueEntryState.Failed, "x", TestData.Now);
        third.Cancel(TestData.Now);
        Should.Throw<DomainException>(() => third.RetryFailed(TestData.Now));
    }

    [Fact]
    public void A_user_pause_never_turns_into_a_quota_pause()
    {
        var job = AnalysisJob.Create("DivX", JobStages.Ai, JobOptions.Default, [(MediaItemId.New(), 1)], TestData.Now);
        job.Start(TestData.Now);
        job.Pause(TestData.Now);

        Should.Throw<DomainException>(() => job.PauseForQuota(TestData.Now.AddHours(1), "ceiling", TestData.Now));
    }

    [Fact]
    public void Series_sampling_keeps_one_episode_per_encode_group_and_season()
    {
        var show = "Maple Court|1994";
        var s1 = Enumerable.Range(1, 10).Select(_ => Episode(show, 1, ResolutionClass.Sd, "mpeg4", 1100)).ToList();
        var s1Remux = Episode(show, 1, ResolutionClass.Fhd1080, "h264", 8000);
        var s2 = Enumerable.Range(1, 8).Select(i => Episode(show, 2, ResolutionClass.Sd, "mpeg4", 1000 + (i * 20))).ToList();
        var all = s1.Append(s1Remux).Concat(s2).ToList();

        var perGroup = SeriesSamplingPolicy.Select(all, SeriesSamplingMode.OnePerEncodeGroup);
        perGroup.Count.ShouldBe(3, "season 1 SD, season 1 1080p, season 2 SD");
        perGroup.ShouldContain(s1Remux.ItemId);

        SeriesSamplingPolicy.Select(all, SeriesSamplingMode.OnePerSeason).Count.ShouldBe(2);
        SeriesSamplingPolicy.Select(all, SeriesSamplingMode.EveryEpisode).Count.ShouldBe(all.Count);

        // Reproducible: the same episodes are chosen again.
        SeriesSamplingPolicy.Select(all.AsEnumerable().Reverse(), SeriesSamplingMode.OnePerEncodeGroup).ShouldBe(perGroup, ignoreOrder: true);
    }

    [Fact]
    public void Encode_groups_split_by_bitrate_band()
    {
        var a = Episode("x", 1, ResolutionClass.Sd, "mpeg4", 1000);
        var b = Episode("x", 1, ResolutionClass.Sd, "mpeg4", 1100);
        var c = Episode("x", 1, ResolutionClass.Sd, "mpeg4", 2500);
        SeriesSamplingPolicy.EncodeGroup(a).ShouldBe(SeriesSamplingPolicy.EncodeGroup(b));
        SeriesSamplingPolicy.EncodeGroup(a).ShouldNotBe(SeriesSamplingPolicy.EncodeGroup(c));
    }

    [Fact]
    public void Queue_priority_orders_library_then_suspicion_then_low_technical_score()
    {
        var suspect = new AiPriority(3, SuspicionSignals.LiftedBlacksEverywhere, 7.5);
        var plain = new AiPriority(0, SuspicionSignals.None, 4.0);
        var better = new AiPriority(0, SuspicionSignals.None, 6.0);

        JobPriorityPolicy.Compute(LibraryPriority.Normal, suspect).ShouldBeGreaterThan(JobPriorityPolicy.Compute(LibraryPriority.Normal, plain));
        JobPriorityPolicy.Compute(LibraryPriority.Normal, plain).ShouldBeGreaterThan(JobPriorityPolicy.Compute(LibraryPriority.Normal, better));
        JobPriorityPolicy.Compute(LibraryPriority.High, better).ShouldBeGreaterThan(JobPriorityPolicy.Compute(LibraryPriority.Normal, suspect));
    }

    [Fact]
    public void Stages_outcomes_retry_and_completion_of_a_job()
    {
        var job = AnalysisJob.Create("DivX", JobStages.All, JobOptions.Default, [(MediaItemId.New(), 2), (MediaItemId.New(), 1)], TestData.Now);
        job.Start(TestData.Now);
        var first = job.TakeNext(TestData.Now)!;
        job.MarkStageDone(first.Id, JobStages.Capture, TestData.Now);
        job.CountWithStage(JobStages.Capture).ShouldBe(1);
        job.FinishEntryWithOutcome(first.Id, QueueEntryState.Failed, new string('x', 400), TestData.Now);
        first.Outcome!.Length.ShouldBe(300);
        first.LastError.ShouldNotBeNull();

        var second = job.TakeNext(TestData.Now)!;
        job.FinishEntryWithOutcome(second.Id, QueueEntryState.Done, "AI 5.5 DvdRip", TestData.Now);
        job.Status.ShouldBe(JobStatus.Completed);
        job.IsOpen.ShouldBeFalse();

        job.RetryFailed(TestData.Now).ShouldBe(1);
        job.Status.ShouldBe(JobStatus.Running);
        first.State.ShouldBe(QueueEntryState.Pending);
        first.CompletedStages.ShouldBe(JobStages.Capture, "a retry keeps the stages already done");
        job.CompleteIfFinished(TestData.Now).ShouldBeFalse();
    }

    [Fact]
    public void Pause_records_the_user_or_error_reason_and_resume_requeues_in_flight_entries()
    {
        var job = AnalysisJob.Create("DivX", JobStages.Ai, JobOptions.Default, [(MediaItemId.New(), 1)], TestData.Now);
        job.Start(TestData.Now);
        var entry = job.TakeNext(TestData.Now)!;

        job.Pause(TestData.Now);
        job.StatusReason.ShouldBe(AnalysisJob.UserPauseReason);
        job.Pause(TestData.Now, "Stopped by an error: disk full");
        job.StatusReason.ShouldBe("Stopped by an error: disk full");

        job.Resume(TestData.Now);
        job.Status.ShouldBe(JobStatus.Running);
        job.StatusReason.ShouldBeNull();
        entry.State.ShouldBe(QueueEntryState.Pending);

        job.Cancel(TestData.Now);
        Should.Throw<DomainException>(() => job.Resume(TestData.Now));
    }

    private static QualityAnalysis Captured(QualityScore technical, MetricsEvaluation metrics)
    {
        var analysis = QualityAnalysis.Start(MediaItemId.New(), 0, technical, TestData.Now);
        analysis.AddFrame(TestData.Frame(1, MediaFileId.New()));
        analysis.MarkFramesCaptured(metrics, TestData.Now);
        return analysis;
    }

    private static EpisodeCandidate Episode(string show, int season, ResolutionClass resolution, string codec, long kbps) =>
        new(MediaItemId.New(), show, season, resolution, codec, kbps);
}
